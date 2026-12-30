using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Sdp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>
/// The sources of the RTP session (RFC 3550 section 6.3): what each of this side's has sent, what arrived from
/// each of the peer's, and the member table, which counts every source heard and drops one after its BYE or
/// its timeout (sections 6.3.3 to 6.3.5).
/// </summary>
/// <param name="logger">Logging.</param>
internal sealed partial class RtpSources(ILogger logger)
{
    // The most reception blocks a report holds: its count has five bits (RFC 3550 section 6.4.1).
    private const int MaximumBlocks = 31;

    private readonly Lock _gate = new();
    private readonly Dictionary<uint, SentStream> _sent = [];
    private readonly Dictionary<uint, RtpReceiveStatistics> _received = [];
    private readonly Dictionary<uint, Member> _members = [];
    private SessionAgreement _agreement = SessionAgreement.None;
    private long _bytes;
    private long _rateSampledAt = -1;
    private long _rateBytes;
    private double _bitsPerSecond;

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreement">The agreement.</param>
    public void Apply(SessionAgreement agreement) => Volatile.Write(ref _agreement, agreement);

    /// <summary>Notes a sent packet: counts, and the newest RTP timestamp with when it left.</summary>
    /// <param name="header">Its header, with the SSRC it went out under.</param>
    /// <param name="payloadLength">Its payload's length.</param>
    /// <param name="now">When, in microseconds.</param>
    public void OnSent(in RtpHeader header, int payloadLength, long now)
    {
        lock (_gate)
        {
            ref SentStream stream = ref CollectionsMarshal.GetValueRefOrAddDefault(
                _sent,
                header.Ssrc,
                out bool known
            );
            int clockRate = known
                ? stream.ClockRate
                : Volatile.Read(ref _agreement).ClockRateOf(header.PayloadType, sent: true);
            stream = new SentStream(
                clockRate,
                stream.Packets + 1,
                stream.Octets + payloadLength,
                header.Timestamp,
                now
            );
            _bytes += payloadLength;
        }
    }

    /// <summary>Notes a received media packet.</summary>
    /// <param name="header">Its header.</param>
    /// <param name="length">Its length.</param>
    /// <param name="now">When, in microseconds.</param>
    public void OnReceived(in RtpHeader header, int length, long now)
    {
        lock (_gate)
        {
            if (!_received.TryGetValue(header.Ssrc, out RtpReceiveStatistics? statistics))
            {
                statistics = new RtpReceiveStatistics(
                    Volatile.Read(ref _agreement).ClockRateOf(header.PayloadType, sent: false)
                );
                _received[header.Ssrc] = statistics;
            }

            statistics.OnPacket(header.SequenceNumber, header.Timestamp, now);
            _members[header.Ssrc] = new Member(now, now);
            _bytes += length;
        }
    }

    /// <summary>Notes a sender report, which the reception report about its source answers.</summary>
    /// <param name="ssrc">The source.</param>
    /// <param name="ntp">The report's NTP time.</param>
    /// <param name="now">When it arrived, in microseconds.</param>
    public void OnSenderReport(uint ssrc, ulong ntp, long now)
    {
        lock (_gate)
        {
            if (_received.TryGetValue(ssrc, out RtpReceiveStatistics? statistics))
            {
                statistics.OnSenderReport(ntp, now);
            }
        }
    }

    /// <summary>Takes a compound packet's sources into the member table, and a BYE's out of it.</summary>
    /// <param name="rtcp">The packet.</param>
    /// <param name="local">This side's streams.</param>
    /// <param name="now">When it arrived, in microseconds.</param>
    /// <returns>
    /// How many sources report in it, how many left, and the SSRC of this side's that the peer reports from
    /// (RFC 3550 section 8.2), if any.
    /// </returns>
    public (int Reporting, int Left, uint? Colliding) OnCompound(
        ReadOnlySpan<byte> rtcp,
        LocalStreams local,
        long now
    )
    {
        int reporting = 0;
        int left = 0;
        uint? colliding = null;
        lock (_gate)
        {
            foreach (RtcpElement element in RtcpCompound.Enumerate(rtcp))
            {
                if (element.Body.Length < 4)
                {
                    continue;
                }

                if (element.PacketType == RtcpPacketType.Goodbye)
                {
                    left += Leave(element);
                    continue;
                }

                uint sender = BinaryPrimitives.ReadUInt32BigEndian(element.Body);
                bool ours = local.Uses(sender);
                if (
                    element.PacketType
                    is RtcpPacketType.SenderReport
                        or RtcpPacketType.ReceiverReport
                )
                {
                    reporting++;
                    colliding = ours ? sender : colliding;
                }

                if (element.PacketType != RtcpPacketType.SourceDescription && !ours)
                {
                    ref Member member = ref CollectionsMarshal.GetValueRefOrAddDefault(
                        _members,
                        sender,
                        out bool known
                    );
                    member = new Member(now, known ? member.LastRtp : -1);
                }
            }
        }

        return (reporting, left, colliding);
    }

    /// <summary>Drops the peer's sources that were silent for the member timeout (RFC 3550 section 6.3.5).</summary>
    /// <param name="now">The time, in microseconds.</param>
    /// <param name="timeout">The timeout, in microseconds.</param>
    /// <returns>How many left.</returns>
    public int TimeOut(long now, long timeout)
    {
        int removed = 0;
        lock (_gate)
        {
            foreach ((uint ssrc, Member member) in _members)
            {
                if (now - member.LastActivity > timeout)
                {
                    _ = _members.Remove(ssrc);
                    _ = _received.Remove(ssrc);
                    LogTimedOut(logger, ssrc);
                    removed++;
                }
            }
        }

        return removed;
    }

    /// <summary>
    /// The members as RFC 3550 section 6.3 counts them: every local reporting source and every remote source
    /// heard; senders are those that sent RTP within the sender timeout (section 6.3.8).
    /// </summary>
    /// <param name="now">The time, in microseconds.</param>
    /// <param name="senderTimeout">The sender timeout, in microseconds.</param>
    /// <param name="reportingSsrc">The SSRC this side reports from.</param>
    /// <returns>The membership.</returns>
    public RtcpMembership Membership(long now, long senderTimeout, uint reportingSsrc)
    {
        lock (_gate)
        {
            int local = _sent.Count + (_sent.ContainsKey(reportingSsrc) ? 0 : 1);
            int localSenders = _sent.Values.Count(s => now - s.SentAt <= senderTimeout);
            int remoteSenders = _members.Values.Count(m =>
                m.LastRtp >= 0 && now - m.LastRtp <= senderTimeout
            );
            return new RtcpMembership(
                local + _members.Count,
                localSenders + remoteSenders,
                localSenders > 0
            );
        }
    }

    /// <summary>Whether this side has sent from an SSRC.</summary>
    /// <param name="ssrc">The SSRC.</param>
    /// <returns>Whether it has.</returns>
    public bool HasSent(uint ssrc)
    {
        lock (_gate)
        {
            return _sent.ContainsKey(ssrc);
        }
    }

    /// <summary>Whether an SSRC is one of the peer's heard sources.</summary>
    /// <param name="ssrc">The SSRC.</param>
    /// <returns>Whether it is.</returns>
    public bool HasHeard(uint ssrc)
    {
        lock (_gate)
        {
            return _members.ContainsKey(ssrc) || _received.ContainsKey(ssrc);
        }
    }

    /// <summary>Forgets a stream of this side's that left its SSRC.</summary>
    /// <param name="ssrc">The SSRC.</param>
    public void Forget(uint ssrc)
    {
        lock (_gate)
        {
            _ = _sent.Remove(ssrc);
        }
    }

    /// <summary>What the next compound report says.</summary>
    /// <param name="now">The time, in microseconds.</param>
    /// <returns>This side's sending streams and the reception blocks about the peer's.</returns>
    public (
        ImmutableArray<(uint Ssrc, SentStream Stream)> Senders,
        ImmutableArray<RtcpReportBlock> Blocks
    ) Report(long now)
    {
        lock (_gate)
        {
            ImmutableArray<RtcpReportBlock>.Builder blocks =
                ImmutableArray.CreateBuilder<RtcpReportBlock>();
            foreach ((uint ssrc, RtpReceiveStatistics statistics) in _received)
            {
                if (blocks.Count < MaximumBlocks && statistics.Report(ssrc, now) is { } block)
                {
                    blocks.Add(block);
                }
            }

            return ([.. _sent.Select(static p => (p.Key, p.Value))], blocks.DrainToImmutable());
        }
    }

    /// <summary>The media rate both ways, averaged over about a second.</summary>
    /// <param name="now">The time, in microseconds.</param>
    /// <returns>Bits per second.</returns>
    public long MeasuredBitsPerSecond(long now)
    {
        lock (_gate)
        {
            if (_rateSampledAt < 0)
            {
                _rateSampledAt = now;
                _rateBytes = _bytes;
                return 0;
            }

            long elapsed = now - _rateSampledAt;
            if (elapsed >= 100_000)
            {
                double rate = (_bytes - _rateBytes) * 8e6 / elapsed;
                _bitsPerSecond += (1 - Math.Exp(-elapsed / 1e6)) * (rate - _bitsPerSecond);
                _rateSampledAt = now;
                _rateBytes = _bytes;
            }

            return (long)_bitsPerSecond;
        }
    }

    [LoggerMessage(
        EventId = 1190,
        Level = LogLevel.Debug,
        Message = "RTP source {Ssrc} left the session (BYE, RFC 3550 section 6.3.7)"
    )]
    private static partial void LogLeft(ILogger logger, uint ssrc);

    [LoggerMessage(
        EventId = 1191,
        Level = LogLevel.Debug,
        Message = "RTP source {Ssrc} timed out of the session (RFC 3550 section 6.3.5)"
    )]
    private static partial void LogTimedOut(ILogger logger, uint ssrc);

    private int Leave(in RtcpElement goodbye)
    {
        int left = 0;
        for (int i = 0; i < goodbye.ReportCount && (i + 1) * 4 <= goodbye.Body.Length; i++)
        {
            uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(goodbye.Body[(i * 4)..]);
            if (_members.Remove(ssrc))
            {
                _ = _received.Remove(ssrc);
                LogLeft(logger, ssrc);
                left++;
            }
        }

        return left;
    }

    // A source of the peer's: when it was last heard, and when it last sent RTP (-1 never).
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Member(long LastActivity, long LastRtp);
}
