using System.Runtime.InteropServices;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>
/// Reports what arrived to the peer's congestion control: RFC 8888's feedback, or transport-wide feedback where the
/// peer offers only that.
/// </summary>
/// <param name="clock">The connection's clock, which stamps the reports.</param>
/// <param name="channel">Sends the reports.</param>
/// <param name="streams">This side's streams, one of which reports.</param>
internal sealed class CongestionFeedbackGenerator(
    ConnectionClock clock,
    RtcpChannel channel,
    LocalStreams streams
)
{
    /// <summary>The least time between two reports, and so how often one may be due.</summary>
    public const long MinimumSpacingMicros = 10_000;

    // SCReAMv2 section 5, after libwebrtc's: a report goes once a frame's last packet (the marker) has arrived, once
    // 16 packets are unreported, or 25 ms after the first unreported arrival; reports are at least 10 ms apart and at
    // most 250 ms, and together stay under 500 kbit/s.
    private const int PacketsPerReport = 16;
    private const long MaximumSpacingMicros = 250_000;
    private const long MarkerWaitMicros = 25_000;
    private const double MaximumBytesPerMicro = 500_000 / 8.0 / 1_000_000;

    // Bytes a report costs beyond its RTCP (UDP, IP, SRTCP), for the rate limit.
    private const int OverheadBytes = 42;

    // One packet's RTCP stays under this, so it fits a path MTU with SRTCP and the transport around it; a longer
    // report is split across packets (RFC 8888 section 3.1).
    private const int MaximumPacketBytes = 1200;

    // Room for the empty report's own fields beyond the counted blocks.
    private const int PacketCapacity = MaximumPacketBytes + 64;

    // An RFC 8888 packet's header, sender SSRC and timestamp.
    private const int FixedBytes = 12;

    // The most packets one report block covers, so a block alone fits a packet.
    private const int MaximumRun = 512;

    private readonly Lock _gate = new();
    private readonly Dictionary<uint, CcfbReceiveTracker> _trackers = [];
    private readonly List<CcfbStreamReport> _blocks = [];
    private readonly CcfbMetricStore _metrics = new();
    private readonly TransportFeedbackTracker _transport = new();
    private readonly List<TransportPacketArrival> _arrivals = [];
    private bool _agreed;
    private bool _transportWide;
    private byte _transportCount;
    private uint _lastSsrc;

    private long _firstUnreported = -1;
    private int _unreported;
    private bool _frameEnded;
    private long _next;
    private long _last = -1;
    private double _debtBytes;

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreement">The agreement.</param>
    public void Apply(SessionAgreement agreement)
    {
        lock (_gate)
        {
            _agreed = agreement.HasCongestionFeedback;
            _transportWide = agreement.TransportWideFeedback;
        }
    }

    /// <summary>Notes a packet that arrived, and reports when a frame has ended and the spacing allows.</summary>
    /// <param name="header">Its header, as it crossed the wire.</param>
    /// <param name="now">When it arrived, in microseconds.</param>
    /// <param name="ecn">Its ECN field.</param>
    public void OnArrival(in RtpHeader header, long now, byte ecn)
    {
        lock (_gate)
        {
            if (!_transportWide)
            {
                ref CcfbReceiveTracker? tracker = ref CollectionsMarshal.GetValueRefOrAddDefault(
                    _trackers,
                    header.Ssrc,
                    out _
                );
                tracker ??= new CcfbReceiveTracker();
                tracker.OnPacket(header.SequenceNumber, now, ecn);
            }
            else if (header.Extensions.TransportSequence is { } sequence)
            {
                _transport.OnPacket(sequence, now);
                _lastSsrc = header.Ssrc;
            }
            else
            {
                return;
            }

            if (_firstUnreported < 0)
            {
                _firstUnreported = now;
            }

            _frameEnded |= header.Marker;
            _unreported++;
            ReportIfDue(now);
        }
    }

    /// <summary>Reports when one is due without a further arrival.</summary>
    public void OnTick()
    {
        lock (_gate)
        {
            ReportIfDue(clock.Micros);
        }
    }

    // A block's bytes: SSRC, begin and count, then two bytes a packet padded to 32 bits.
    private static int BlockLength(CcfbStreamReport block) =>
        8 + ((block.Metrics.Length + 1) / 2 * 4);

    private void ReportIfDue(long now)
    {
        bool due =
            _agreed
            && _firstUnreported >= 0
            && now >= _next
            && (
                _frameEnded
                || _unreported >= PacketsPerReport
                || now - _firstUnreported >= MarkerWaitMicros
            );
        if (!due)
        {
            return;
        }

        _firstUnreported = -1;
        _frameEnded = false;
        _unreported = 0;
        if (_transportWide)
        {
            ReportTransportWide(now);
        }
        else
        {
            ReportPerStream(now);
        }
    }

    // Every stream's blocks since the last report, in as many packets as fit the size limit.
    private void ReportPerStream(long now)
    {
        _blocks.Clear();
        _metrics.Clear();
        foreach ((uint ssrc, CcfbReceiveTracker tracker) in _trackers)
        {
            tracker.AddToFeedback(ssrc, now, MaximumRun, _blocks, _metrics);
        }

        Schedule(now, _blocks.Sum(BlockLength) + FixedBytes + OverheadBytes);

        // The middle 32 bits of the NTP time the sender reports carry (RFC 8888 section 3.1).
        uint timestamp = (uint)(clock.NtpAt(now) >> 16);
        ReadOnlySpan<CcfbStreamReport> left = CollectionsMarshal.AsSpan(_blocks);
        while (!left.IsEmpty)
        {
            int count = 1;
            int length = FixedBytes + BlockLength(left[0]);
            while (count < left.Length && length + BlockLength(left[count]) <= MaximumPacketBytes)
            {
                length += BlockLength(left[count]);
                count++;
            }

            OutgoingRtcp packet = channel.BeginFeedback(PacketCapacity);
            packet.Advance(
                Ccfb.Build(packet.Free, streams.ReportingSsrc, left[..count], timestamp)
            );
            _ = channel.SendAsync(packet, "congestion feedback", CancellationToken.None);
            left = left[count..];
        }
    }

    private void ReportTransportWide(long now)
    {
        _arrivals.Clear();
        _transport.TakeReport(_arrivals);
        Schedule(now, 20 + (_arrivals.Count * 2) + OverheadBytes);
        ReadOnlySpan<TransportPacketArrival> left = CollectionsMarshal.AsSpan(_arrivals);
        while (true)
        {
            // Each packet starts at a received one, which sets its reference time.
            while (!left.IsEmpty && left[0].ArrivalMicros is null)
            {
                left = left[1..];
            }

            if (left.IsEmpty)
            {
                return;
            }

            OutgoingRtcp packet = channel.BeginFeedback(PacketCapacity);
            packet.Advance(
                TransportFeedback.Build(
                    packet.Free,
                    streams.ReportingSsrc,
                    _lastSsrc,
                    _transportCount++,
                    left,
                    MaximumPacketBytes,
                    out int consumed
                )
            );
            _ = channel.SendAsync(packet, "transport feedback", CancellationToken.None);
            left = left[Math.Max(1, consumed)..];
        }
    }

    // When the next report may go, from the bytes reports have cost against the rate limit.
    private void Schedule(long now, int bytes)
    {
        if (_last >= 0)
        {
            _debtBytes = Math.Max(0, _debtBytes - ((now - _last) * MaximumBytesPerMicro));
        }

        _last = now;
        _debtBytes += bytes;
        _next =
            now
            + Math.Clamp(
                (long)(_debtBytes / MaximumBytesPerMicro),
                MinimumSpacingMicros,
                MaximumSpacingMicros
            );
    }
}
