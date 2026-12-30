using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Net;
using Agash.StreamTransport.WebRtc.Sdp;
using Agash.StreamTransport.WebRtc.Turn;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>
/// ICE as the descriptions run it: this side's credentials, the agent once an offer or answer starts it, and
/// the candidates of both sides. What the peer signals before the agent runs waits for it.
/// </summary>
/// <param name="options">The servers, sockets and timing.</param>
/// <param name="loggerFactory">Logging.</param>
/// <param name="time">The clock.</param>
/// <param name="meterFactory">Where the metrics' meter comes from.</param>
internal sealed class IceSession(
    PeerConnectionOptions options,
    ILoggerFactory loggerFactory,
    TimeProvider time,
    IMeterFactory? meterFactory
) : IAsyncDisposable
{
    // The round trip assumed before one is measured, as libwebrtc's NACK requester does (kDefaultRtt).
    private static readonly TimeSpan _defaultRoundTrip = TimeSpan.FromMilliseconds(100);

    private readonly Lock _gate = new();
    private readonly List<IceCandidate> _earlyCandidates = [];
    private readonly List<IceCandidate> _localCandidates = [];
    private SdpMediaDescription? _remote;

    // The peer's end-of-candidates, held until ICE starts (RFC 8838 section 14).
    private bool _remoteEnded;
    private bool _closing;

    [SuppressMessage("Usage", "CA2213", Justification = "DisposeAsync disposes it.")]
    private IceAgent? _agent;

    /// <summary>Raised for each candidate this side gathers.</summary>
    public event EventHandler<IceCandidate>? CandidateGathered;

    /// <summary>Gets the running agent; null before an offer or answer started it.</summary>
    public IceAgent? Agent => Volatile.Read(ref _agent);

    /// <summary>Gets this side's credentials, new with every restart.</summary>
    public IceCredentials Credentials { get; private set; } = IceCredentials.Generate();

    /// <summary>Gets the selected path; null while there is none.</summary>
    public IcePath? SelectedPath => Agent?.SelectedPath;

    /// <summary>Gets the selected path's round trip; null before one is measured.</summary>
    public TimeSpan? RoundTrip => Agent?.SelectedRoundTrip;

    /// <summary>
    /// Gets how long a repair takes to come: a round trip. One is asked for, and served, no more often.
    /// </summary>
    public TimeSpan RepairRoundTrip =>
        RoundTrip is { } measured && measured > TimeSpan.Zero ? measured : _defaultRoundTrip;

    /// <summary>Gets the candidates gathered so far under the current credentials.</summary>
    public ImmutableArray<IceCandidate> LocalCandidates
    {
        get
        {
            lock (_localCandidates)
            {
                return [.. _localCandidates];
            }
        }
    }

    /// <summary>Makes the agent and starts gathering and checking.</summary>
    /// <param name="role">This side's role.</param>
    /// <param name="attach">Subscribes to the agent before it runs.</param>
    /// <exception cref="ObjectDisposedException">The connection closed meanwhile.</exception>
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The session keeps the agent and disposes it when it closes, or here when it could not be started."
    )]
    public void Start(IceRole role, Action<IceAgent> attach)
    {
        var agent = new IceAgent(
            Credentials,
            role,
            options.IncludeLoopback,
            loggerFactory.CreateLogger<IceAgent>(),
            socketFactory: options.SocketFactory
                ?? new UdpIceSocketFactory(options.LocalAddressPreferences),
            timings: options.IceTimings,
            timeProvider: time,
            transportPolicy: options.IceTransportPolicy,
            meterFactory: meterFactory
        );
        try
        {
            foreach (IPEndPoint stun in options.StunServers)
            {
                agent.AddStunServer(stun);
            }

            foreach (TurnServer turn in options.TurnServers)
            {
                agent.AddTurnServer(turn);
            }

            agent.LocalCandidateGathered += OnCandidateGathered;
            attach(agent);
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_closing, this);
                if (_remote is { } remote)
                {
                    Apply(agent, remote);
                }

                Volatile.Write(ref _agent, agent);
                agent.Start();
                foreach (IceCandidate candidate in _earlyCandidates)
                {
                    agent.AddRemoteCandidate(candidate);
                }

                _earlyCandidates.Clear();
                if (_remoteEnded)
                {
                    agent.EndRemoteCandidates();
                    _remoteEnded = false;
                }
            }
        }
        catch
        {
            // Runs on its own: disposing twice, as when the connection closes later, does no more.
            _ = agent.DisposeAsync().AsTask();
            throw;
        }
    }

    /// <summary>Restarts ICE under new credentials (RFC 8445 section 9).</summary>
    public void Restart()
    {
        Credentials = IceCredentials.Generate();

        // A restart gathers anew; the old candidates belong to the old credentials.
        lock (_localCandidates)
        {
            _localCandidates.Clear();
        }

        Agent?.Restart(Credentials);
    }

    /// <summary>Takes the peer's credentials and options from the section that carries the transport.</summary>
    /// <param name="transport">The section.</param>
    public void SetRemote(SdpMediaDescription transport)
    {
        lock (_gate)
        {
            _remote = transport;
            if (_agent is { } agent)
            {
                Apply(agent, transport);
            }
        }
    }

    /// <summary>Adds a candidate of the peer's; one that arrives after the close is ignored.</summary>
    /// <param name="candidate">The candidate.</param>
    public void AddRemoteCandidate(IceCandidate candidate)
    {
        lock (_gate)
        {
            if (_closing)
            {
                return;
            }

            if (_agent is { } agent)
            {
                agent.AddRemoteCandidate(candidate);
            }
            else
            {
                _earlyCandidates.Add(candidate);
            }
        }
    }

    /// <summary>Takes the peer's end-of-candidates indication (RFC 8838 section 14).</summary>
    public void EndRemoteCandidates()
    {
        lock (_gate)
        {
            if (_closing)
            {
                return;
            }

            if (_agent is { } agent)
            {
                agent.EndRemoteCandidates();
            }
            else
            {
                _remoteEnded = true;
            }
        }
    }

    /// <summary>From here on nothing starts and nothing the peer signals is taken.</summary>
    public void BeginClose()
    {
        lock (_gate)
        {
            _closing = true;
        }
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        BeginClose();
        return Agent?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    private static void Apply(IceAgent agent, SdpMediaDescription transport)
    {
        agent.SetRemoteCredentials(new IceCredentials(transport.IceUfrag, transport.IcePwd));
        agent.SetRemoteOptions(transport.IceOptions);
    }

    private void OnCandidateGathered(object? sender, IceCandidate candidate)
    {
        lock (_localCandidates)
        {
            _localCandidates.Add(candidate);
        }

        CandidateGathered?.Invoke(this, candidate);
    }
}
