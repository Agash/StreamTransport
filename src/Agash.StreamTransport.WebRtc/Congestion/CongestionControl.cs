using System.Net;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtcp;
using Agash.StreamTransport.WebRtc.Sdp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Congestion;

/// <summary>
/// The sending side of congestion control: numbers every packet sent, maps the peer's feedback (RFC 8888, or
/// transport-wide) onto those numbers, and feeds the resolved outcomes to the controller, the ECN check and the
/// path MTU search.
/// </summary>
/// <param name="controller">The controller.</param>
/// <param name="clock">The connection's clock.</param>
/// <param name="ecn">ECN marking, which follows the controller's feedback.</param>
/// <param name="pathMtu">The path MTU searches.</param>
/// <param name="logger">Logging.</param>
internal sealed partial class CongestionControl(
    ICongestionController controller,
    ConnectionClock clock,
    EcnMarking ecn,
    PathMtuSearches pathMtu,
    ILogger logger
)
{
    // Feedback arrives on the receive path while the pacer sends and the process timer ticks; the controller,
    // the maps and the scratch lists take one lock.
    private readonly Lock _gate = new();

    // Every sent packet's number, by SSRC and RTP sequence number and by transport-wide sequence number: one slot
    // a sequence number, so sending allocates nothing and nothing needs pruning.
    private readonly Dictionary<uint, long[]> _sentBySequence = [];
    private readonly long[] _sentByTransport = new long[ushort.MaxValue + 1];
    private readonly DeliveryTracker _delivery = new();
    private readonly List<PacketReport> _reports = [];
    private readonly List<PacketObservation> _observations = [];
    private readonly List<CcfbStreamReport> _streams = [];
    private readonly CcfbMetricStore _metrics = new();
    private readonly List<TransportPacketArrival> _arrivals = [];
    private bool _transportWide;
    private long _lastPacketId;
    private long _reportTimestamp = -1;
    private double _lossRate;

    // The last path media went over, to tell a move to new addresses from NAT rebinding.
    private IcePath? _lastPath;

    /// <summary>Raised with each new estimate, as the controller made it.</summary>
    public event EventHandler<CapacityEstimate>? Estimated;

    /// <summary>Gets the controller's latest estimate.</summary>
    public CapacityEstimate Current => controller.Current;

    /// <summary>
    /// Gets the rolling loss rate. Path MTU probes are left out: one lost to its size says nothing about the
    /// path's health.
    /// </summary>
    public double LossRate => Volatile.Read(ref _lossRate);

    /// <summary>Gets where the path's ECN support stands.</summary>
    public EcnState EcnState
    {
        get
        {
            lock (_gate)
            {
                return ecn.State;
            }
        }
    }

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreement">The agreement.</param>
    public void Apply(SessionAgreement agreement)
    {
        lock (_gate)
        {
            _transportWide = agreement.TransportWideFeedback;
            ecn.Agree(agreement.Ecn);
        }
    }

    /// <summary>Whether the send window has room.</summary>
    /// <param name="bytes">The packet's size.</param>
    /// <returns>Whether it may go.</returns>
    public bool MayTransmit(int bytes)
    {
        lock (_gate)
        {
            return controller.CanTransmit(bytes, clock.Now);
        }
    }

    /// <summary>Notes an encoded frame, so the controller can leave room for ones larger than nominal.</summary>
    /// <param name="bytes">Its size.</param>
    /// <param name="queueDelay">How long the pacer's queue is.</param>
    public void OnMediaFrame(int bytes, TimeSpan queueDelay)
    {
        lock (_gate)
        {
            controller.OnMediaFrame(bytes, queueDelay, clock.Now);
        }
    }

    /// <summary>Numbers a packet as it leaves and decides its ECN codepoint.</summary>
    /// <param name="ssrc">Its SSRC, as it goes out.</param>
    /// <param name="sequence">Its sequence number.</param>
    /// <param name="transportSequence">Its transport-wide sequence number, if it carries one.</param>
    /// <param name="size">Its size.</param>
    /// <param name="traffic">Its class.</param>
    /// <returns>The codepoint.</returns>
    public EcnCodepoint OnSent(
        uint ssrc,
        ushort sequence,
        ushort? transportSequence,
        int size,
        TrafficClass traffic
    )
    {
        lock (_gate)
        {
            TimeSpan now = clock.Now;
            long id = ++_lastPacketId;
            var packet = new SentPacket(id, size, now, traffic);
            ref long[]? sent = ref CollectionsMarshal.GetValueRefOrAddDefault(
                _sentBySequence,
                ssrc,
                out _
            );
            sent ??= new long[ushort.MaxValue + 1];
            sent[sequence] = id;
            if (transportSequence is { } transport)
            {
                _sentByTransport[transport] = id;
            }

            _delivery.OnSent(packet);
            controller.OnPacketSent(packet);
            if (traffic == TrafficClass.Probe)
            {
                pathMtu.OnProbeSent(id);
            }

            return ecn.MarkFor(id, now);
        }
    }

    /// <summary>Takes a compound packet's congestion feedback, if it carries any.</summary>
    /// <param name="rtcp">The packet.</param>
    public void OnFeedback(ReadOnlySpan<byte> rtcp)
    {
        CapacityEstimate estimate;
        lock (_gate)
        {
            _reports.Clear();
            _observations.Clear();
            if (!(_transportWide ? CollectTransportWide(rtcp) : CollectPerStream(rtcp)))
            {
                return;
            }

            TimeSpan now = clock.Now;
            TimeSpan? roundTrip = _delivery.OnFeedback(
                CollectionsMarshal.AsSpan(_reports),
                now,
                _observations
            );
            if (_observations.Count == 0 && roundTrip is null)
            {
                return;
            }

            ReadOnlySpan<PacketObservation> resolved = CollectionsMarshal.AsSpan(_observations);
            ecn.Observe(resolved, now);
            pathMtu.Observe(resolved, now);
            NoteLoss(resolved);
            estimate = controller.OnFeedback(resolved, roundTrip, now);
        }

        Estimated?.Invoke(this, estimate);
    }

    /// <summary>The process tick: packets no feedback mentioned in time, and the controller's own adaptation.</summary>
    public void OnTick()
    {
        CapacityEstimate estimate;
        lock (_gate)
        {
            TimeSpan now = clock.Now;
            _observations.Clear();
            _delivery.OnTick(now, _observations);
            if (_observations.Count > 0)
            {
                ReadOnlySpan<PacketObservation> resolved = CollectionsMarshal.AsSpan(_observations);
                ecn.Observe(resolved, now);
                pathMtu.Observe(resolved, now);
                _ = controller.OnFeedback(resolved, roundTrip: null, now);
            }

            estimate = controller.OnTick(now);
        }

        Estimated?.Invoke(this, estimate);
    }

    /// <summary>
    /// Follows media to another path. On new addresses the controller and its round-trip estimate start over,
    /// since the old path's capacity says nothing about the new one; only a port change (NAT rebinding) keeps
    /// them (RFC 9000 section 9.4). The new pair's round trip, measured by its keep-alives while it stood by,
    /// seeds the controller, so its first window fits the path it is on. The pacer keeps its queue and NACK
    /// repairs what the switch lost.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="roundTrip">Its round trip, when measured.</param>
    public void OnPathChanged(IcePath path, TimeSpan? roundTrip)
    {
        CapacityEstimate? estimate = null;
        lock (_gate)
        {
            if (_lastPath is { } previous && !SameAddresses(previous, path))
            {
                _delivery.OnPathChanged();
                foreach (long[] sent in _sentBySequence.Values)
                {
                    Array.Clear(sent);
                }

                Array.Clear(_sentByTransport);
                controller.OnPathChanged(roundTrip, clock.Now);
                estimate = controller.Current;
            }

            _lastPath = path;
            ecn.OnPathChanged();
        }

        if (estimate is { } restarted)
        {
            LogRestarted(logger, path.Remote, roundTrip ?? TimeSpan.Zero);
            Estimated?.Invoke(this, restarted);
        }
    }

    // How long the receiver held a packet's arrival. One received with no usable time (unknown, after the
    // report, or over range) is still received (RFC 8888 section 3.1).
    private static TimeSpan? Held(CcfbMetric metric) =>
        metric.Received
        && metric.ArrivalTimeOffset is not Ccfb.ArrivalTimeUnknown and not Ccfb.ArrivalTimeOverRange
            ? TimeSpan.FromTicks(metric.ArrivalTimeOffset * TimeSpan.TicksPerSecond / 1024)
            : null;

    private static bool SameAddresses(IcePath a, IcePath b) =>
        a.Local.Address.Equals(b.Local.Address) && a.Remote.Address.Equals(b.Remote.Address);

    [LoggerMessage(
        EventId = 1172,
        Level = LogLevel.Information,
        Message = "Media moved to new addresses ({Remote}); congestion control starts over from a {RoundTrip} round trip"
    )]
    private static partial void LogRestarted(ILogger logger, IPEndPoint remote, TimeSpan roundTrip);

    // A number recurs after 65536 packets, so a slot older than that many packets is one from before the wrap.
    private bool IsCurrent(long id) => id != 0 && id > _lastPacketId - 0x10000;

    // RFC 8888: each reported sequence number of each stream.
    private bool CollectPerStream(ReadOnlySpan<byte> rtcp)
    {
        _streams.Clear();
        _metrics.Clear();
        if (!Ccfb.TryParse(rtcp, out _, out uint timestamp, _streams, _metrics))
        {
            return false;
        }

        TimeSpan reportedAt = Unwrap(timestamp);
        foreach (CcfbStreamReport stream in _streams)
        {
            if (!_sentBySequence.TryGetValue(stream.Ssrc, out long[]? sent))
            {
                continue;
            }

            for (int i = 0; i < stream.Metrics.Length; i++)
            {
                long id = sent[(ushort)(stream.BeginSequence + i)];
                if (IsCurrent(id))
                {
                    CcfbMetric metric = stream.Metrics.Span[i];
                    _reports.Add(
                        new PacketReport(
                            id,
                            metric.Received,
                            reportedAt - Held(metric),
                            (EcnCodepoint)(metric.Ecn & 0x03)
                        )
                    );
                }
            }
        }

        return true;
    }

    private bool CollectTransportWide(ReadOnlySpan<byte> rtcp)
    {
        _arrivals.Clear();
        if (!TransportFeedback.TryParse(rtcp, _arrivals))
        {
            return false;
        }

        foreach (TransportPacketArrival arrival in _arrivals)
        {
            long id = _sentByTransport[arrival.Sequence];
            if (IsCurrent(id))
            {
                _reports.Add(
                    new PacketReport(
                        id,
                        arrival.ArrivalMicros is not null,
                        arrival.ArrivalMicros is { } at ? TimeSpan.FromMicroseconds(at) : null,
                        EcnCodepoint.NotEct
                    )
                );
            }
        }

        return true;
    }

    // The report timestamp is the middle 32 bits of NTP time, 1/65536 s, wrapping every 18 hours: extended across
    // wraps, as a time on the receiver's clock.
    private TimeSpan Unwrap(uint compact)
    {
        _reportTimestamp =
            _reportTimestamp < 0
                ? compact
                : _reportTimestamp + (int)(compact - (uint)_reportTimestamp);
        return TimeSpan.FromTicks(_reportTimestamp * TimeSpan.TicksPerSecond / 65536);
    }

    private void NoteLoss(ReadOnlySpan<PacketObservation> observations)
    {
        int resolved = 0;
        int lost = 0;
        foreach (PacketObservation observation in observations)
        {
            if (
                observation.Packet.Class != TrafficClass.Probe
                && observation.Outcome != PacketOutcome.Unreported
            )
            {
                resolved++;
                lost += observation.Outcome == PacketOutcome.Lost ? 1 : 0;
            }
        }

        if (resolved > 0)
        {
            double sample = (double)lost / resolved;
            Volatile.Write(
                ref _lossRate,
                _lossRate <= 0 ? sample : (_lossRate * 0.8) + (sample * 0.2)
            );
        }
    }
}
