using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Stun;
using Agash.StreamTransport.Threading;
using Agash.StreamTransport.WebRtc.Turn;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>
/// A full-ICE agent (RFC 8445) over UDP with trickle (RFC 8838): it gathers host candidates (one socket
/// per local address, so the source address is pinned) and relayed candidates from TURN servers
/// (RFC 8656, reached over UDP, TCP or TLS), runs STUN connectivity checks against trickled remote
/// candidates, nominates, and keeps consent (RFC 7675) on the selected pair and warm alternates.
/// Non-STUN datagrams on its sockets (DTLS, SRTP) are surfaced through <see cref="DataReceived"/>;
/// outbound media goes through <see cref="SendAsync"/>.
/// </summary>
/// <remarks>
/// The protocol is an <see cref="IceStateMachine"/>; this drives it: it owns the sockets and their
/// receive loops, hands the machine datagrams and the time, sends what it asks, raises its events, and
/// sleeps on the injected clock until the machine next needs the time.
/// </remarks>
internal sealed partial class IceAgent : IAsyncDisposable
{
    /// <summary>
    /// The free bytes a datagram should have in front of it: the largest framing a relay puts there, a
    /// TURN Send indication to an IPv6 peer (RFC 8656 section 11.4: STUN header, XOR-PEER-ADDRESS and the
    /// DATA attribute's header).
    /// </summary>
    public const int SendHeadroom = 48;

    /// <summary>The free bytes a datagram should have after it: the padding to 4 bytes a relay adds.</summary>
    public const int SendTailroom = 3;

    /// <summary>How long the previous generation's path is kept once a restart has selected a new one, at most.</summary>
    /// <remarks>
    /// Long enough for the peer to select the new pair too, which it does on the same nomination, and
    /// to move its media there; data arriving on the new pair ends it sooner.
    /// </remarks>
    public static readonly TimeSpan RestartOverlap = TimeSpan.FromSeconds(2);

    private readonly IceStateMachine _machine;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly long _origin;
    private readonly bool _includeLoopback;
    private readonly IIceSocketFactory _socketFactory;
    private readonly IceTransportPolicy _policy;
    private readonly List<TurnServer> _turnServers = [];

    // Servers not to allocate on again before the time given (RFC 8656 section 7.4).
    private readonly Dictionary<TurnServer, TimeSpan> _turnHolds = [];
    private readonly WakeSignal _wake;
    private readonly Lock _gate = new();
    private readonly Dictionary<int, LocalSocket> _sockets = [];

    // Make before break across a restart: the previous generation's sockets stay open, and its selected
    // pair keeps carrying media, until the restarted session selects a pair and that pair carries data
    // (or a grace period passes). Under the lock.
    private readonly List<LocalSocket> _retiring = [];
    private readonly WebRtcMetrics _metrics;

    // Every socket has its own receive loop, and the old path and a warm standby both carry packets
    // around a switch; handlers (SRTP replay windows, RTCP, depacketizers) see one packet at a time.
    private readonly Lock _delivery = new();

    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "DisposeAsync takes it out of the field and disposes it."
    )]
    private CancellationTokenSource? _cts;
    private Task? _timerLoop;
    private int _nextHandle;
    private int _generation;
    private int _pendingRelays;
    private TaskCompletionSource _gathered = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private int _state = (int)IceConnectionState.New;

    // The selected pair as one object, so a reader never sees one selection's socket with another's peer.
    private Selection? _selection;
    private Selection? _standby;
    private Selection? _carrying;
    private ITimer? _retireTimer;

    /// <summary>
    /// Initializes a new instance of the <see cref="IceAgent"/> class.
    /// Creates an agent. <paramref name="role"/> follows the offer/answer (offerer = controlling).
    /// <paramref name="socketFactory"/> defaults to real UDP; tests inject an in-memory one.
    /// </summary>
    /// <param name="localCredentials">This agent's ufrag and password.</param>
    /// <param name="role">Controlling or controlled.</param>
    /// <param name="includeLoopback">Whether to gather loopback candidates.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="socketFactory">Creates the sockets candidates are gathered on.</param>
    /// <param name="timings">Check pacing, retransmission and consent timing.</param>
    /// <param name="timeProvider">The clock that paces checks and measures consent; the system's when null.</param>
    /// <param name="transportPolicy">Which candidates to gather.</param>
    /// <param name="meterFactory">Where the metrics' meter comes from (<see cref="WebRtcDiagnostics.MeterName"/>); one shared meter when null.</param>
    public IceAgent(
        IceCredentials localCredentials,
        IceRole role,
        bool includeLoopback = false,
        ILogger<IceAgent>? logger = null,
        IIceSocketFactory? socketFactory = null,
        IceTimings? timings = null,
        TimeProvider? timeProvider = null,
        IceTransportPolicy transportPolicy = IceTransportPolicy.All,
        IMeterFactory? meterFactory = null
    )
    {
        _policy = transportPolicy;
        _metrics = WebRtcMetrics.For(meterFactory);
        _time = timeProvider ?? TimeProvider.System;
        _origin = _time.GetTimestamp();
        _includeLoopback = includeLoopback;
        _socketFactory = socketFactory ?? new UdpIceSocketFactory();
        _logger = logger ?? NullLogger<IceAgent>.Instance;
        _machine = new IceStateMachine(
            localCredentials,
            role,
            timings ?? IceTimings.Default,
            _logger,
            _metrics
        );
        _wake = new WakeSignal(_time, () => Now);
    }

    /// <summary>Raised once per gathered local candidate (trickle these to the peer).</summary>
    public event EventHandler<IceCandidate>? LocalCandidateGathered;

    /// <summary>Raised when the connection state changes.</summary>
    public event EventHandler<IceConnectionState>? StateChanged;

    /// <summary>
    /// Raised for every non-STUN datagram received (DTLS / SRTP), with the source endpoint and the packet's
    /// 2-bit ECN mark (0 when the platform does not surface it). The buffer is the agent's reused receive
    /// buffer, borrowed only for the synchronous duration of the handler: the handler may read and mutate it in
    /// place (SRTP decrypts into it) but must copy anything it keeps beyond the call. It is raised for one
    /// packet at a time across all of the agent's sockets.
    /// </summary>
    public event EventHandler<IceDatagram>? DataReceived;

    /// <summary>
    /// Raised when the checks of a restarted ICE session select their first pair: the new session has
    /// its own 5-tuple from here, which a new DTLS association needs (RFC 8842 section 6).
    /// </summary>
    public event EventHandler? RestartCompleted;

    /// <summary>
    /// Raised when the selected pair changes to another local socket or remote endpoint: what the path
    /// carries (its ECN support, its capacity) may differ on the new one.
    /// </summary>
    public event EventHandler<IcePath?>? SelectedPathChanged;

    /// <summary>Gets the current connection state.</summary>
    public IceConnectionState State => (IceConnectionState)Volatile.Read(ref _state);

    /// <summary>
    /// Gets a value indicating whether the agent can move media to another pair on its own; when false (the peer does not do
    /// renomination and a pair was nominated), leaving the selected pair takes an ICE restart.
    /// </summary>
    public bool CanMovePath
    {
        get
        {
            lock (_gate)
            {
                return _machine.CanMovePath;
            }
        }
    }

    /// <summary>
    /// Gets how often the selected path was shown to carry packets both ways: each answer to a check on the
    /// selected pair, and each newly selected pair. A rise after a failure shows the path works again.
    /// </summary>
    public long PathConfirmations
    {
        get
        {
            lock (_gate)
            {
                return _machine.PathConfirmations;
            }
        }
    }

    /// <summary>Gets the selected candidate pair's local and remote endpoints, or null while none is selected.</summary>
    public IcePath? SelectedPath =>
        Volatile.Read(ref _selection) is { } selection
            ? new IcePath(
                selection.Socket.Socket.LocalEndPoint,
                selection.Remote,
                selection.LocalKind,
                selection.RemoteKind
            )
            : null;

    /// <summary>
    /// Gets the selected pair's round trip, smoothed over its connectivity and consent checks; null before one is
    /// answered.
    /// </summary>
    public TimeSpan? SelectedRoundTrip
    {
        get
        {
            lock (_gate)
            {
                return _machine.SelectedRoundTrip;
            }
        }
    }

    /// <summary>Gets this agent's local credentials (rotated on an ICE restart).</summary>
    public IceCredentials LocalCredentials
    {
        get
        {
            lock (_gate)
            {
                return _machine.LocalCredentials;
            }
        }
    }

    /// <summary>Gets a value indicating whether a standby pair on another interface is ready for repairs.</summary>
    public bool HasStandby => Volatile.Read(ref _standby) is not null;

    // Monotonic time since the agent was created; wall-clock steps do not move it.
    private TimeSpan Now => _time.GetElapsedTime(_origin);

    /// <summary>Sets the remote agent's credentials (from the peer's SDP). Required before checks can pass.</summary>
    /// <param name="remote">The remote credentials.</param>
    public void SetRemoteCredentials(IceCredentials remote)
    {
        lock (_gate)
        {
            _machine.SetRemoteCredentials(remote);
        }
    }

    /// <summary>
    /// Sets the ICE options the peer signals (its <c>a=ice-options</c>); renomination needs both sides.
    /// </summary>
    /// <param name="remote">The peer's options.</param>
    public void SetRemoteOptions(IceOptions remote)
    {
        lock (_gate)
        {
            _machine.SetRemoteOptions(remote);
        }
    }

    /// <summary>
    /// Adds a STUN server to query for server-reflexive candidates (the public mapping behind a NAT).
    /// Call before <see cref="Start"/>.
    /// </summary>
    /// <param name="server">The server.</param>
    public void AddStunServer(IPEndPoint server)
    {
        lock (_gate)
        {
            _machine.AddStunServer(server);
        }
    }

    /// <summary>
    /// Adds a TURN server to allocate a relayed candidate on, one per address family the server
    /// resolves to. Call before <see cref="Start"/>.
    /// </summary>
    /// <param name="server">The server and its credentials.</param>
    public void AddTurnServer(TurnServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        lock (_gate)
        {
            _turnServers.Add(server);
        }
    }

    /// <summary>
    /// Binds a UDP socket per local address and raises <see cref="LocalCandidateGathered"/> for each host
    /// candidate, then starts checking. Relayed candidates follow as their allocations complete. Call once.
    /// </summary>
    public void Start()
    {
        _cts = new CancellationTokenSource();
        lock (_gate)
        {
            Gather(_cts.Token);
            _machine.Start(Now);
        }

        Report();
        _timerLoop = TimerLoopAsync(_cts.Token);
        StartRelays(_cts.Token);
    }

    /// <summary>Adds a remote candidate learned via signaling (trickle ICE).</summary>
    /// <param name="candidate">The candidate.</param>
    public void AddRemoteCandidate(IceCandidate candidate)
    {
        lock (_gate)
        {
            _machine.AddRemoteCandidate(candidate);
        }
    }

    /// <summary>Takes the peer's end-of-candidates indication (RFC 8838 section 14).</summary>
    public void EndRemoteCandidates()
    {
        lock (_gate)
        {
            _machine.EndRemoteCandidates();
        }
    }

    /// <summary>
    /// Waits until every candidate the agent gathers has been raised: host candidates, server-reflexive
    /// ones from the STUN servers that answer, relayed ones from the TURN servers that allocate. A peer
    /// that does not trickle (WHIP, WHEP) needs them all in one description. Waits at most
    /// <paramref name="limit"/>; what has been gathered by then is what there is.
    /// </summary>
    /// <param name="limit">The longest to wait.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>A task that completes when gathering finished or the limit passed.</returns>
    public async Task WhenGatheredAsync(
        TimeSpan limit,
        CancellationToken cancellationToken = default
    )
    {
        Task gathered;
        lock (_gate)
        {
            gathered = _gathered.Task;
        }

        try
        {
            await gathered.WaitAsync(limit, _time, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Deliberately not logged: a server that does not answer leaves gathering at what it found.
        }
    }

    /// <summary>
    /// Sends a datagram that has <see cref="SendHeadroom"/> free bytes in front of it over the selected
    /// pair, so a relay frames it in place. Dropped while no pair is selected.
    /// </summary>
    /// <param name="buffer">The buffer, the datagram inside it.</param>
    /// <param name="offset">Where the datagram starts.</param>
    /// <param name="length">The datagram's length.</param>
    /// <param name="marking">Its DSCP and ECN codepoint.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>A task that completes when the datagram is handed to the socket.</returns>
    public async ValueTask SendInPlaceAsync(
        Memory<byte> buffer,
        int offset,
        int length,
        IpMarking marking,
        CancellationToken cancellationToken
    )
    {
        if (Volatile.Read(ref _selection) is not { } selection)
        {
            return;
        }

        await selection
            .Socket.Socket.SendInPlaceAsync(
                buffer,
                offset,
                length,
                selection.Remote,
                marking,
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Sends a media or DTLS datagram over the selected pair. While no pair is selected (during a
    /// recovery) the datagram is dropped: it would be lost on the dead path anyway, and the media pump
    /// must not fault while ICE re-nominates.
    /// </summary>
    /// <param name="data">The datagram.</param>
    /// <param name="marking">Its DSCP and ECN codepoint; none by default.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>A task that completes when the datagram is handed to the socket.</returns>
    public async ValueTask SendAsync(
        ReadOnlyMemory<byte> data,
        IpMarking marking = default,
        CancellationToken cancellationToken = default
    )
    {
        if (Volatile.Read(ref _selection) is not { } selection)
        {
            return;
        }

        await selection
            .Socket.Socket.SendAsync(data, selection.Remote, marking, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Sends a datagram over the standby pair, a valid pair on another local interface than the selected
    /// one, so repairs travel a path independent of the media's; false, and nothing sent, when there is
    /// none.
    /// </summary>
    /// <param name="buffer">The buffer, the datagram inside it with <see cref="SendHeadroom"/> before it.</param>
    /// <param name="offset">Where the datagram starts.</param>
    /// <param name="length">The datagram's length.</param>
    /// <param name="marking">Its DSCP; never ECT, as the standby path's ECN is not validated.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>Whether it was sent on a standby pair.</returns>
    public async ValueTask<bool> TrySendOnStandbyAsync(
        Memory<byte> buffer,
        int offset,
        int length,
        IpMarking marking = default,
        CancellationToken cancellationToken = default
    )
    {
        if (Volatile.Read(ref _standby) is not { } standby)
        {
            return false;
        }

        await standby
            .Socket.Socket.SendInPlaceAsync(
                buffer,
                offset,
                length,
                standby.Remote,
                marking with
                {
                    Ecn = EcnCodepoint.NotEct,
                },
                cancellationToken
            )
            .ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Re-checks every candidate pair at once, for a network change, while media keeps flowing on the
    /// selected pair; the agent moves only when another pair is valid and ranks higher. The DTLS-SRTP
    /// session above is bound to the peer's certificate, so its keys and rollover counter carry across a
    /// switch.
    /// </summary>
    public void TriggerRecovery()
    {
        lock (_gate)
        {
            Regather(_cts?.Token ?? CancellationToken.None);
            _machine.TriggerRecovery();
        }

        Report();
        _wake.Signal();
    }

    /// <summary>
    /// Takes the role a new offer/answer exchange gives, as when this side's offer was refused and it
    /// answers the peer's instead (RFC 8445 section 6.1.1).
    /// </summary>
    /// <param name="role">The role.</param>
    public void SetRole(IceRole role)
    {
        lock (_gate)
        {
            _machine.SetRole(role);
        }
    }

    /// <summary>
    /// Full ICE restart (RFC 8445 section 9): fresh local credentials, freshly gathered host candidates
    /// (trickled again), and new checks under the new credentials. The DTLS-SRTP session carries on.
    /// </summary>
    /// <remarks>
    /// Make before break, as libwebrtc does: media keeps going over the path selected before the restart
    /// until the restarted checks select a new one and data arrives over it, or
    /// <see cref="RestartOverlap"/> after that. A restart that fails ends it too.
    /// </remarks>
    /// <param name="newLocalCredentials">The new credentials.</param>
    public void Restart(IceCredentials newLocalCredentials)
    {
        lock (_gate)
        {
            _retiring.AddRange(_sockets.Values);
            _carrying = _selection;
            _retireTimer?.Dispose();
            _retireTimer = null;
            _sockets.Clear();
            _generation++;
            _machine.Restart(newLocalCredentials);
            Gather(_cts?.Token ?? CancellationToken.None);
        }

        lock (_gate)
        {
            if (_gathered.Task.IsCompleted)
            {
                _gathered = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously
                );
            }
        }

        Report();
        StartRelays(_cts?.Token ?? CancellationToken.None);
        _wake.Signal();
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        // Idempotent: callers commonly stop and then dispose, which routes here twice.
        CancellationTokenSource? cts = Interlocked.Exchange(ref _cts, value: null);
        if (cts is null)
        {
            return;
        }

        await cts.CancelAsync().ConfigureAwait(false);
        if (_timerLoop is { } loop)
        {
            await loop.ConfigureAwait(false);
        }

        lock (_gate)
        {
            foreach (LocalSocket socket in _sockets.Values)
            {
                socket.Socket.Dispose();
            }

            _sockets.Clear();
            RetireLocked();
        }

        cts.Dispose();
    }

    // RFC 8656 section 7.4: how long a refusal keeps the client off the server. A mismatch that
    // survived three client ports keeps it off two minutes, a full server one minute; refused
    // credentials, a forbidden or malformed request and an unsupported family or transport are not
    // retried, as nothing this agent can change would make them succeed.
    private static TimeSpan? HoldFor(int code) =>
        code switch
        {
            437 => TimeSpan.FromMinutes(2),
            486 or 508 => TimeSpan.FromMinutes(1),
            400 or 401 or 403 or 440 or 441 or 442 => Timeout.InfiniteTimeSpan,
            _ => null,
        };

    private static string TransportName(TurnTransport transport) =>
        transport switch
        {
            TurnTransport.Udp => "udp",
            TurnTransport.Tcp => "tcp",
            _ => "tls",
        };

    // Binds a socket per usable local address and hands each to the machine. Called holding the lock.
    private void Gather(CancellationToken cancellationToken)
    {
        if (_policy == IceTransportPolicy.Relay)
        {
            return;
        }

        foreach (IPAddress address in _socketFactory.GetLocalAddresses(_includeLoopback))
        {
            Bind(address, cancellationToken);
        }
    }

    // Binds a host socket on an address and hands it to the machine. Called holding the lock.
    private void Bind(IPAddress address, CancellationToken cancellationToken)
    {
        if (!_socketFactory.TryBind(address, out IIceSocket? socket))
        {
            return; // The family is unavailable or the address is not bindable.
        }

        int handle = _nextHandle++;
        LocalSocket local = new(handle, socket);
        _sockets[handle] = local;
        _machine.AddLocalEndpoint(handle, socket.LocalEndPoint);
        local.Receiving = ReceiveLoopAsync(local, cancellationToken);
    }

    // Continual gathering, as libwebrtc's GATHER_CONTINUALLY and pion's GatherContinually: an address that
    // came up gets a socket and a host candidate (raised for trickling, and paired with every remote
    // candidate known, so a peer that can reach it learns it from the checks alone), and an address that
    // went away loses its socket and pairs. Relayed endpoints are left alone; their allocation fails over
    // by consent. Called holding the lock, after the agent started.
    private void Regather(CancellationToken cancellationToken)
    {
        if (_policy == IceTransportPolicy.Relay || _cts is null)
        {
            return;
        }

        HashSet<IPAddress> current = [.. _socketFactory.GetLocalAddresses(_includeLoopback)];
        HashSet<IPAddress> bound = [];
        foreach (LocalSocket local in _sockets.Values.ToList())
        {
            if (local.Kind != IceCandidateKind.Host)
            {
                continue;
            }

            IPAddress address = local.Socket.LocalEndPoint.Address;
            if (current.Contains(address))
            {
                _ = bound.Add(address);
                continue;
            }

            _machine.RemoveLocalEndpoint(local.Handle, Now);
            _ = _sockets.Remove(local.Handle);
            local.Socket.Dispose();
        }

        foreach (IPAddress address in current)
        {
            if (!bound.Contains(address))
            {
                Bind(address, cancellationToken);
            }
        }
    }

    // Allocates on every TURN server in the background; each relay joins as a local endpoint when ready.
    private void StartRelays(CancellationToken cancellationToken)
    {
        int generation;
        TurnServer[] servers;
        lock (_gate)
        {
            generation = _generation;
            servers = [.. _turnServers];
        }

        foreach (TurnServer server in servers)
        {
            TimeSpan until;
            lock (_gate)
            {
                until = _turnHolds.GetValueOrDefault(server);
            }

            if (until > Now)
            {
                LogTurnHeld(server.Host, until - Now);
                continue;
            }

            _ = Interlocked.Increment(ref _pendingRelays);
            _ = TrackAsync(AllocateRelaysAsync(server, generation, cancellationToken));
        }

        CheckGathered();
    }

    private async Task TrackAsync(Task allocation)
    {
        try
        {
            await allocation.ConfigureAwait(false);
        }
        finally
        {
            _ = Interlocked.Decrement(ref _pendingRelays);
            CheckGathered();
        }
    }

    // Gathering is complete when no reflexive query or relay allocation is outstanding.
    private void CheckGathered()
    {
        lock (_gate)
        {
            if (_machine.PendingGathers == 0 && Volatile.Read(ref _pendingRelays) == 0)
            {
                _ = _gathered.TrySetResult();
            }
        }
    }

    // One allocation per address family the server resolves to, IPv6 first.
    private async Task AllocateRelaysAsync(
        TurnServer server,
        int generation,
        CancellationToken cancellationToken
    )
    {
        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(server.Host, out IPAddress? literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(server.Host, cancellationToken)
                    .ConfigureAwait(false);
        }
        catch (SocketException exception)
        {
            LogTurnUnresolved(exception, server.Host);
            return;
        }
        catch (OperationCanceledException)
        {
            // Deliberately not logged: the agent stopped while resolving.
            return;
        }

        IEnumerable<IPAddress> perFamily = addresses
            .Where(static a =>
                a.AddressFamily is AddressFamily.InterNetworkV6 or AddressFamily.InterNetwork
            )
            .GroupBy(static a => a.AddressFamily)
            .OrderByDescending(static g => g.Key == AddressFamily.InterNetworkV6)
            .Select(static g => g.First());
        await Task.WhenAll(
                perFamily.Select(address =>
                    AllocateRelayAsync(
                        server,
                        new IPEndPoint(address, server.Port),
                        generation,
                        cancellationToken
                    )
                )
            )
            .ConfigureAwait(false);
    }

    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "It becomes one of the sockets the agent disposes, or is disposed here when the agent moved on."
    )]
    private async Task AllocateRelayAsync(
        TurnServer server,
        IPEndPoint endpoint,
        int generation,
        CancellationToken cancellationToken
    )
    {
        TurnAllocation allocation;
        try
        {
            allocation = await TurnAllocation
                .AllocateAsync(server, endpoint, _time, _logger, cancellationToken)
                .ConfigureAwait(false);
            _metrics.TurnAllocations.Add(
                1,
                WebRtcMetrics.Transport(TransportName(server.Transport)),
                WebRtcMetrics.Outcome("allocated")
            );
        }
        catch (OperationCanceledException)
        {
            // Deliberately not logged: the agent stopped while allocating.
            return;
        }
        catch (Exception exception)
            when (exception
                    is TurnException
                        or SocketException
                        or IOException
                        or System.Security.Authentication.AuthenticationException
            )
        {
            _metrics.TurnAllocations.Add(
                1,
                WebRtcMetrics.Transport(TransportName(server.Transport)),
                WebRtcMetrics.Outcome(exception is TurnException ? "refused" : "unreachable")
            );
            LogTurnFailed(exception, server.Host, endpoint);
            if (exception is TurnException { Code: var code } && HoldFor(code) is { } hold)
            {
                lock (_gate)
                {
                    _turnHolds[server] =
                        hold == Timeout.InfiniteTimeSpan ? TimeSpan.MaxValue : Now + hold;
                }
            }

            return;
        }

        lock (_gate)
        {
            if (cancellationToken.IsCancellationRequested || generation != _generation)
            {
                allocation.Dispose();
                return;
            }

            int handle = _nextHandle++;
            LocalSocket local = new(handle, allocation, IceCandidateKind.Relayed);
            _sockets[handle] = local;
            _machine.AddLocalEndpoint(
                handle,
                allocation.LocalEndPoint,
                IceCandidateKind.Relayed,
                allocation.MappedAddress
            );
            local.Receiving = ReceiveLoopAsync(local, cancellationToken);
        }

        Report();
        _wake.Signal();
    }

    // Sends what the machine asks, then sleeps until it next needs the time or until a call from outside
    // leaves it something to send.
    private async Task TimerLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                TimeSpan? deadline;
                lock (_gate)
                {
                    _machine.HandleTimeout(Now);
                    deadline = _machine.NextTimeout;
                }

                Report();
                await SendPendingAsync(cancellationToken).ConfigureAwait(false);
                if (deadline is { } next)
                {
                    _ = await _wake.WaitUntilAsync(next, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await _wake.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Deliberately not logged: cancellation is how the agent stops.
        }
    }

    private async Task ReceiveLoopAsync(LocalSocket local, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[2048];
        while (!cancellationToken.IsCancellationRequested)
        {
            IceReceiveResult result;
            try
            {
                result = await local
                    .Socket.ReceiveAsync(buffer, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Deliberately not logged: cancellation is how the agent stops receiving.
                return;
            }
            catch (ObjectDisposedException)
            {
                // Deliberately not logged: a restart closed this socket.
                return;
            }
            catch (SocketException)
            {
                // Deliberately not logged: an ICMP port-unreachable from a check to a dead candidate
                // surfaces here, once per such check.
                continue;
            }
            catch (IOException exception)
            {
                // A TURN server's TCP or TLS connection closed; the relay's pairs fail over by consent.
                LogSocketClosed(exception, local.Socket.LocalEndPoint);
                return;
            }

            if (
                StunMessageReader.TryParse(
                    buffer.AsSpan(0, result.Length),
                    out StunMessageReader stun
                )
            )
            {
                lock (_gate)
                {
                    _machine.HandleStun(local.Handle, result.RemoteEndPoint, stun, Now);
                }

                Report();
                CheckGathered();
                await SendPendingAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // Data shows the pair it came over receiving, which is how a silent path is noticed in
                // a receiving timeout and how the controlled side follows the controlling side's switch.
                bool previousSession;
                lock (_gate)
                {
                    previousSession = _retiring.Contains(local);
                    _machine.NoteDataReceived(local.Handle, result.RemoteEndPoint, Now);
                    if (
                        _retiring.Count > 0
                        && _carrying is null
                        && _selection is { } selected
                        && ReferenceEquals(selected.Socket, local)
                        && selected.Remote.Equals(result.RemoteEndPoint)
                    )
                    {
                        RetireLocked();
                    }
                }

                // DTLS or SRTP, in the reused buffer: the handler runs before the next receive. A handler
                // that throws loses its packet, never the socket: an ended loop leaves the path deaf to
                // consent while sending carries on, until ICE declares it dead.
                try
                {
                    lock (_delivery)
                    {
                        DataReceived?.Invoke(
                            this,
                            new IceDatagram(
                                buffer.AsMemory(0, result.Length),
                                result.RemoteEndPoint,
                                result.Ecn,
                                previousSession
                            )
                        );
                    }
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    LogDataHandlerFailed(exception, result.RemoteEndPoint);
                }
            }
        }
    }

    // Raises what the machine reported and publishes its selection, outside the lock.
    private void Report()
    {
        // Most reports carry no events and leave the selection as it was; neither allocates then.
        List<IceEvent>? events = null;
        bool pathChanged;
        bool restartCompleted = false;
        lock (_gate)
        {
            while (_machine.TryPollEvent(out IceEvent iceEvent))
            {
                (events ??= []).Add(iceEvent);
            }

            Selection? previous = _selection;
            Selection? next =
                _machine.Selected is { } pair
                && _sockets.TryGetValue(pair.Local, out LocalSocket? chosen)
                    ? Selection.Reuse(
                        previous,
                        chosen,
                        pair.Remote,
                        pair.LocalKind,
                        pair.RemoteKind
                    )
                    : null;

            // Until a restart selects a pair, the previous generation's carries on; once one is selected
            // the old sockets stay open to receive what the peer sends before it moves.
            if (_retiring.Count > 0)
            {
                if (next is null && _machine.State != IceConnectionState.Failed)
                {
                    next = _carrying;
                }
                else if (next is null)
                {
                    RetireLocked();
                }
                else if (_carrying is not null)
                {
                    restartCompleted = true;
                    _carrying = null;
                    // ! The state is the object the callback was registered with.
                    _retireTimer = _time.CreateTimer(
                        static state => ((IceAgent)state!).Retire(),
                        this,
                        RestartOverlap,
                        Timeout.InfiniteTimeSpan
                    );
                }
            }

            pathChanged =
                !ReferenceEquals(previous?.Socket, next?.Socket)
                || !Equals(previous?.Remote, next?.Remote);
            Volatile.Write(ref _selection, next);
            Volatile.Write(
                ref _standby,
                _machine.Standby(Now) is { } standby
                && _sockets.TryGetValue(standby.Local, out LocalSocket? other)
                    ? Selection.Reuse(
                        _standby,
                        other,
                        standby.Remote,
                        IceCandidateKind.Host,
                        IceCandidateKind.Host
                    )
                    : null
            );
        }

        if (pathChanged)
        {
            try
            {
                SelectedPathChanged?.Invoke(this, SelectedPath);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                LogEventHandlerFailed(exception);
            }
        }

        if (restartCompleted)
        {
            try
            {
                RestartCompleted?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                LogEventHandlerFailed(exception);
            }
        }

        if (events is null)
        {
            return;
        }

        foreach (IceEvent iceEvent in events)
        {
            // A subscriber that throws is logged; the loop that reported keeps running.
            try
            {
                if (iceEvent.Candidate is { } candidate)
                {
                    LocalCandidateGathered?.Invoke(this, candidate);
                }
                else if (
                    Interlocked.Exchange(ref _state, (int)iceEvent.State) != (int)iceEvent.State
                )
                {
                    StateChanged?.Invoke(this, iceEvent.State);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                LogEventHandlerFailed(exception);
            }
        }
    }

    private void Retire()
    {
        lock (_gate)
        {
            RetireLocked();
        }
    }

    // Closes the previous generation's sockets. Called holding the lock.
    private void RetireLocked()
    {
        foreach (LocalSocket socket in _retiring)
        {
            socket.Socket.Dispose();
        }

        _retiring.Clear();
        _carrying = null;
        _retireTimer?.Dispose();
        _retireTimer = null;
    }

    // Sends what the machine asked to send, then gives back the buffers rented for it.
    private async ValueTask SendPendingAsync(CancellationToken cancellationToken)
    {
        (IIceSocket? Socket, IceTransmit Transmit)[] batch = ArrayPool<(
            IIceSocket?,
            IceTransmit
        )>.Shared.Rent(16);
        int count = 0;
        lock (_gate)
        {
            while (_machine.TryPollTransmit(out IceTransmit transmit))
            {
                if (count == batch.Length)
                {
                    (IIceSocket?, IceTransmit)[] larger = ArrayPool<(
                        IIceSocket?,
                        IceTransmit
                    )>.Shared.Rent(count * 2);
                    batch.AsSpan(0, count).CopyTo(larger);
                    ArrayPool<(IIceSocket?, IceTransmit)>.Shared.Return(batch, clearArray: true);
                    batch = larger;
                }

                batch[count++] = (
                    _sockets.TryGetValue(transmit.Local, out LocalSocket? socket)
                        ? socket.Socket
                        : null,
                    transmit
                );
            }
        }

        try
        {
            for (int i = 0; i < count; i++)
            {
                (IIceSocket? socket, IceTransmit transmit) = batch[i];
                if (socket is not null)
                {
                    await SendTransmitAsync(socket, transmit, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }
        finally
        {
            for (int i = 0; i < count; i++)
            {
                if (batch[i].Transmit.Pooled)
                {
                    ArrayPool<byte>.Shared.Return(batch[i].Transmit.Buffer);
                }
            }

            ArrayPool<(IIceSocket?, IceTransmit)>.Shared.Return(batch, clearArray: true);
        }
    }

    private async ValueTask SendTransmitAsync(
        IIceSocket socket,
        IceTransmit transmit,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await socket
                .SendAsync(transmit.Data, transmit.Destination, default, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SocketException exception)
        {
            // A check to an unreachable candidate; the machine retransmits or gives up on the pair.
            LogSendFailed(exception, transmit.Destination);
        }
        catch (ObjectDisposedException)
        {
            // Deliberately not logged: a restart closed the socket, and its pairs went with it.
        }
    }

    [LoggerMessage(
        EventId = 1110,
        Level = LogLevel.Debug,
        Message = "ICE send to {Destination} failed"
    )]
    private partial void LogSendFailed(Exception exception, IPEndPoint destination);

    [LoggerMessage(
        EventId = 1111,
        Level = LogLevel.Error,
        Message = "A packet from {Source} failed in its handler; it is dropped and receiving goes on"
    )]
    private partial void LogDataHandlerFailed(Exception exception, IPEndPoint source);

    [LoggerMessage(
        EventId = 1112,
        Level = LogLevel.Warning,
        Message = "TURN server {Server} did not resolve"
    )]
    private partial void LogTurnUnresolved(Exception exception, string server);

    [LoggerMessage(
        EventId = 1113,
        Level = LogLevel.Warning,
        Message = "TURN allocation on {Server} at {Endpoint} failed; no relayed candidate from it"
    )]
    private partial void LogTurnFailed(Exception exception, string server, IPEndPoint endpoint);

    [LoggerMessage(
        EventId = 1187,
        Level = LogLevel.Information,
        Message = "TURN server {Server} refused an allocation earlier; not asking it again for {Remaining}"
    )]
    private partial void LogTurnHeld(string server, TimeSpan remaining);

    [LoggerMessage(
        EventId = 1114,
        Level = LogLevel.Warning,
        Message = "The connection behind {Local} closed"
    )]
    private partial void LogSocketClosed(Exception exception, IPEndPoint local);

    [LoggerMessage(EventId = 1115, Level = LogLevel.Error, Message = "An ICE event handler failed")]
    private partial void LogEventHandlerFailed(Exception exception);

    private sealed class LocalSocket(
        int handle,
        IIceSocket socket,
        IceCandidateKind kind = IceCandidateKind.Host
    )
    {
        public int Handle { get; } = handle;

        public IIceSocket Socket { get; } = socket;

        public IceCandidateKind Kind { get; } = kind;

        public Task? Receiving { get; set; }
    }

    private sealed record Selection(
        LocalSocket Socket,
        IPEndPoint Remote,
        IceCandidateKind LocalKind,
        IceCandidateKind RemoteKind
    )
    {
        // The selection there is, when it is this one.
        public static Selection Reuse(
            Selection? current,
            LocalSocket socket,
            IPEndPoint remote,
            IceCandidateKind localKind,
            IceCandidateKind remoteKind
        ) =>
            current is not null
            && ReferenceEquals(current.Socket, socket)
            && current.Remote.Equals(remote)
            && current.LocalKind == localKind
            && current.RemoteKind == remoteKind
                ? current
                : new Selection(socket, remote, localKind, remoteKind);
    }
}
