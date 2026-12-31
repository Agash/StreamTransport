using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Congestion;

/// <summary>
/// The path MTU searches of a connection (RFC 8899), one per pair of local and remote addresses (RFC 9000 section
/// 14.2): when ICE moves media to a pair it has used before, what was learned there still holds, and a new pair
/// starts at the base size. With RFC 8888 feedback RTP is an acknowledged transport, so a search runs as QUIC's
/// does (section 14.3): the feedback acknowledges or loses every packet, probes included, and no probe timer is
/// needed.
/// </summary>
internal sealed partial class PathMtuSearches
{
    // A relayed pair's datagrams travel inside TURN framing, at most a Send indication: the STUN header, an IPv6
    // XOR-PEER-ADDRESS, the DATA attribute header and its padding (RFC 8656 sections 10 and 11).
    private const int TurnFramingRoom = 52;

    private readonly PathMtuOptions? _options;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<
        (IPEndPoint Local, IPEndPoint Remote),
        PathMtuDiscovery
    > _searches = [];
    private PathMtuDiscovery? _current;
    private int _size;
    private int _unrefused;

    public PathMtuSearches(PathMtuOptions? options, bool enabled, ILogger logger)
    {
        _options = enabled ? options : null;
        _options?.Validate();
        _logger = logger;
        _size = (options ?? new PathMtuOptions()).BaseSize;
        _unrefused = _size;
    }

    /// <summary>Raised with the new size when <see cref="MaximumDatagramSize"/> changes.</summary>
    public event EventHandler<int>? Changed;

    /// <summary>
    /// Gets the largest datagram to send: what the search has confirmed on the current path, or the base size
    /// while it has confirmed nothing larger or is not running.
    /// </summary>
    public int MaximumDatagramSize => Volatile.Read(ref _size);

    /// <summary>
    /// Gets the largest datagram the current path has not refused. Media cut for a larger path than this one goes
    /// while it is within this size (RFC 8899 section 4.1): dropping it would lose it for certain, and what arrives
    /// confirms its size.
    /// </summary>
    public int LargestUnrefusedSize => Volatile.Read(ref _unrefused);

    /// <summary>Takes up the search of the pair ICE settled on, new or as it was left.</summary>
    /// <param name="path">The pair.</param>
    public void Select(IcePath path)
    {
        if (_options is not { } options)
        {
            return;
        }

        int? changed;
        lock (_gate)
        {
            if (!_searches.TryGetValue((path.Local, path.Remote), out PathMtuDiscovery? search))
            {
                search = new PathMtuDiscovery(
                    path.LocalKind == IceCandidateKind.Relayed ? Relayed(options) : options
                );
                _searches[(path.Local, path.Remote)] = search;
            }

            // A probe still out on the old pair is answered, if at all, on that pair's feedback.
            _current?.OnProbeAbandoned();
            _current = search;
            changed = Update(search);
        }

        Raise(changed);
    }

    /// <summary>The size to probe next, when the search wants a probe.</summary>
    /// <param name="now">The time.</param>
    /// <param name="largest">The largest probe that can be built.</param>
    /// <returns>The datagram size; null for no probe.</returns>
    public int? TakeProbe(TimeSpan now, int largest)
    {
        lock (_gate)
        {
            return _current?.TakeProbe(now, largest);
        }
    }

    /// <summary>Notes the number a probe went out under.</summary>
    /// <param name="packetId">The number.</param>
    public void OnProbeSent(long packetId)
    {
        lock (_gate)
        {
            _current?.OnProbeSent(packetId);
        }
    }

    /// <summary>Notes a probe that was taken and did not go out.</summary>
    public void OnProbeAbandoned()
    {
        lock (_gate)
        {
            _current?.OnProbeAbandoned();
        }
    }

    /// <summary>Takes resolved packets: each acknowledged or lost, for the search and black hole detection.</summary>
    /// <param name="observations">The packets.</param>
    /// <param name="now">The time.</param>
    public void Observe(ReadOnlySpan<PacketObservation> observations, TimeSpan now)
    {
        int? changed;
        lock (_gate)
        {
            if (_current is not { } search || observations.IsEmpty)
            {
                return;
            }

            foreach (PacketObservation observation in observations)
            {
                SentPacket packet = observation.Packet;

                // A probe nobody reported is tried again like a lost one; other unreported packets say nothing.
                if (
                    observation.Outcome == PacketOutcome.Lost
                    || (
                        observation.Outcome == PacketOutcome.Unreported
                        && packet.Class == TrafficClass.Probe
                    )
                )
                {
                    search.OnLost(packet.Id, packet.Size, now);
                }
                else if (observation.Outcome != PacketOutcome.Unreported)
                {
                    _ = search.OnAcknowledged(packet.Id, packet.Size);
                }
            }

            if (search.CheckBlackHole(now))
            {
                LogBlackHole(_logger, search.Current);
            }

            changed = Update(search);
        }

        Raise(changed);
    }

    private static PathMtuOptions Relayed(PathMtuOptions options) =>
        options with
        {
            MaximumSize = Math.Max(options.BaseSize, options.MaximumSize - TurnFramingRoom),
        };

    [LoggerMessage(
        EventId = 1170,
        Level = LogLevel.Information,
        Message = "Path MTU: datagrams up to {Size} bytes"
    )]
    private static partial void LogSize(ILogger logger, int size);

    [LoggerMessage(
        EventId = 1171,
        Level = LogLevel.Warning,
        Message = "Packets above the base size are being lost as a smaller path MTU would lose them; back to {Size}-byte datagrams"
    )]
    private static partial void LogBlackHole(ILogger logger, int size);

    private int? Update(PathMtuDiscovery search)
    {
        Volatile.Write(ref _unrefused, search.LargestUnrefused);
        int size = search.Current;
        return Interlocked.Exchange(ref _size, size) == size ? null : size;
    }

    private void Raise(int? changed)
    {
        if (changed is { } size)
        {
            LogSize(_logger, size);
            Changed?.Invoke(this, size);
        }
    }
}
