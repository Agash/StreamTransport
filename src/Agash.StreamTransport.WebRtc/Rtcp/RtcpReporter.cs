using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Net.Sockets;
using Agash.StreamTransport.WebRtc.Congestion;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>
/// RTCP reports (RFC 3550 section 6, RFC 8834 section 4.1): a compound report on the RTCP schedule, with a
/// sender report for each source this side sends and a receiver report for its receiving source, a reception
/// block for each source it receives, and the CNAME and MID of each; and what the peer's reports say.
/// </summary>
/// <param name="core">What the connection shares.</param>
/// <param name="channel">Sends the reports.</param>
/// <param name="sources">The session's sources.</param>
/// <param name="sections">Each stream's section.</param>
/// <param name="breakers">The streams' circuit breakers, which reception blocks feed.</param>
internal sealed class RtcpReporter(
    ConnectionCore core,
    RtcpChannel channel,
    RtpSources sources,
    StreamSections sections,
    StreamBreakers breakers
) : IAsyncDisposable
{
    // RFC 3550 section 6.2: what a session with no stated bandwidth is taken to have at least, as GStreamer's
    // rtpsession does; the measured media rate counts when higher.
    private const long MinimumSessionBitsPerSecond = 64_000;

    // UDP and IP headers, which RFC 3550 section 6.2 counts in the average RTCP packet size.
    private const int UdpIpv4Overhead = 28;
    private const int UdpIpv6Overhead = 48;

    // A report with its 31 reception blocks, and the sources a connection has.
    private const int ReportCapacity = 1400;
    private const int MaximumSources = 31;

    private readonly Lock _gate = new();
    private readonly RtcpScheduler _scheduler = new(core.Options.RegularRtcpInterval);
    private RtcpMembership _membership = new(2, 0, WeSent: false);
    private SessionAgreement _agreement = SessionAgreement.None;
    private long _roundTripMicros;

    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "DisposeAsync takes it out of the field and disposes it."
    )]
    private ITimer? _timer;

    /// <summary>Raised for each sender report from the peer.</summary>
    public event EventHandler<ReceivedSenderReport>? SenderReportReceived;

    /// <summary>
    /// Gets the round trip the peer's reception reports measured against this side's sender reports (RFC 3550
    /// section 6.4.1), or zero before one arrived.
    /// </summary>
    public TimeSpan RoundTrip => TimeSpan.FromMicroseconds(Interlocked.Read(ref _roundTripMicros));

    /// <summary>Gets the offset between the two sides' wall clocks.</summary>
    public PeerClock PeerClock { get; } = new();

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreement">The agreement.</param>
    public void Apply(SessionAgreement agreement) => Volatile.Write(ref _agreement, agreement);

    /// <summary>Starts reporting.</summary>
    public void Start()
    {
        if (_timer is not null)
        {
            return;
        }

        channel.Sent += OnSent;
        long now = core.Clock.Micros;
        lock (_gate)
        {
            _membership = Membership(now);
            _scheduler.Start(now, _membership, Bandwidth(now));
        }

        // ! The state is the object the callback was registered with.
        _timer = core.Clock.Time.CreateTimer(
            static s => ((RtcpReporter)s!).OnTimer(),
            this,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan
        );
        Reschedule(now);
    }

    /// <summary>Takes the reports of a compound packet and its sources.</summary>
    /// <param name="rtcp">The packet.</param>
    /// <param name="wireLength">Its length on the wire.</param>
    /// <returns>The SSRC of this side's the peer reports from, if any.</returns>
    public uint? OnReceived(ReadOnlySpan<byte> rtcp, int wireLength)
    {
        long now = core.Clock.Micros;
        (int reporting, int left, uint? colliding) = sources.OnCompound(rtcp, core.Streams, now);
        lock (_gate)
        {
            // RFC 8108 section 5.3.1 divides the size by the sources reporting in the packet.
            _scheduler.Count(wireLength + UdpIpOverhead(), reporting);
            if (left > 0)
            {
                MembersLeft(now, left);
            }
        }

        foreach (RtcpElement element in RtcpCompound.Enumerate(rtcp))
        {
            if (element.PacketType == RtcpPacketType.SenderReport && element.Body.Length >= 24)
            {
                OnSenderReport(element.Body, now);
                OnReceptionBlocks(element.Body[24..], element.ReportCount, now);
            }
            else if (
                element.PacketType == RtcpPacketType.ReceiverReport
                && element.Body.Length >= 4
            )
            {
                OnReceptionBlocks(element.Body[4..], element.ReportCount, now);
            }
        }

        return colliding;
    }

    /// <summary>Stops reporting, saying goodbye when it had started (RFC 3550 section 6.3.7).</summary>
    /// <returns>A task that completes when it stopped.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _timer, value: null) is { } timer)
        {
            await timer.DisposeAsync().ConfigureAwait(false);
            Send(goodbye: true);
        }
    }

    // A bandwidth every section states, summed; null when one does not.
    private static long? SumOf(SdpDescription description, Func<SdpBandwidth, long?> select)
    {
        long? sum = null;
        foreach (SdpMediaDescription media in description.Media)
        {
            if (media.Rejected)
            {
                continue;
            }

            if (select(media.Bandwidth) is not { } value)
            {
                return null;
            }

            long so = sum ?? 0;
            sum = so > long.MaxValue - value ? long.MaxValue : so + value;
        }

        return sum;
    }

    private int UdpIpOverhead() =>
        core.Ice.SelectedPath is { Local.AddressFamily: AddressFamily.InterNetworkV6 }
            ? UdpIpv6Overhead
            : UdpIpv4Overhead;

    private void OnSent(int length, int reportingSources)
    {
        lock (_gate)
        {
            _scheduler.Count(length + UdpIpOverhead(), reportingSources);
        }
    }

    private void OnSenderReport(ReadOnlySpan<byte> body, long now)
    {
        uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(body);
        ulong ntp = BinaryPrimitives.ReadUInt64BigEndian(body[4..]);
        uint rtpTimestamp = BinaryPrimitives.ReadUInt32BigEndian(body[12..]);
        SenderReportReceived?.Invoke(this, new ReceivedSenderReport(ssrc, ntp, rtpTimestamp));
        PeerClock.OnSenderReport(ntp, core.Clock.NtpAt(now), core.Ice.RoundTrip ?? RoundTrip);
        sources.OnSenderReport(ssrc, ntp, now);
    }

    // What the peer received of this side's sources: the round trip each sender report started, and each
    // stream's loss for its circuit breaker.
    private void OnReceptionBlocks(ReadOnlySpan<byte> blocks, int count, long now)
    {
        for (int i = 0; i < count && (i + 1) * RtcpReportBlock.Length <= blocks.Length; i++)
        {
            var block = RtcpReportBlock.Read(blocks[(i * RtcpReportBlock.Length)..]);
            if (!sources.HasSent(block.Ssrc))
            {
                continue;
            }

            sections.OnReported(block.Ssrc);

            // RTT = arrival - LSR - DLSR, all in the middle 32 bits of NTP time (1/65536 s).
            if (block.LastSenderReport != 0)
            {
                uint arrival = (uint)(core.Clock.NtpAt(now) >> 16);
                uint roundTrip =
                    arrival - block.LastSenderReport - block.DelaySinceLastSenderReport;
                if (roundTrip < 0x8000_0000)
                {
                    _ = Interlocked.Exchange(
                        ref _roundTripMicros,
                        (long)roundTrip * 1_000_000 / 65536
                    );
                }
            }

            breakers.OnReport(
                block.Ssrc,
                block.ExtendedHighestSequence,
                block.FractionLost,
                RoundTrip
            );
        }
    }

    // RFC 3550 section 6.3.6: on expiry, time out silent members, reconsider, and send when due.
    private void OnTimer()
    {
        long now = core.Clock.Micros;
        bool send;
        lock (_gate)
        {
            RtcpBandwidth bandwidth = Bandwidth(now);
            int left = sources.TimeOut(now, _scheduler.MemberTimeout(_membership, bandwidth));
            if (left > 0)
            {
                MembersLeft(now, left);
            }

            _membership = Membership(now);
            send = _scheduler.Expire(now, _membership, bandwidth);
            if (send)
            {
                _scheduler.Sent(now, _membership, bandwidth);
            }
        }

        if (send)
        {
            Send(goodbye: false);
        }

        Reschedule(now);
    }

    private void Reschedule(long now)
    {
        long next;
        lock (_gate)
        {
            next = _scheduler.Next;
        }

        if (next >= 0)
        {
            _ = _timer?.Change(
                TimeSpan.FromMicroseconds(Math.Max(0, next - now)),
                Timeout.InfiniteTimeSpan
            );
        }
    }

    // Under the lock: RFC 3550 section 6.3.4's reverse reconsideration.
    private void MembersLeft(long now, int left)
    {
        int members = _membership.Members - left;
        _scheduler.MembersLeft(now, members, _membership.Members);
        _membership = _membership with { Members = members };
    }

    private RtcpMembership Membership(long now) =>
        sources.Membership(
            now,
            _scheduler.SenderTimeout(_membership, Bandwidth(now)),
            core.Streams.ReportingSsrc
        );

    // RTCP's bandwidth (RFC 3556): the peer's RS and RR when it states them, else 5% of the session bandwidth,
    // which is the peer's CT, the sum of its sections' AS (RFC 8859 section 6.2 sums them under BUNDLE), or the
    // measured media rate both ways.
    private RtcpBandwidth Bandwidth(long now)
    {
        SdpDescription remote = Volatile.Read(ref _agreement).Remote;
        long session = remote.Bandwidth.ConferenceTotal
            ?? SumOf(remote, static b => b.ApplicationSpecific)
            ?? sources.MeasuredBitsPerSecond(now);
        return RtcpBandwidth.From(
            Math.Max(session, MinimumSessionBitsPerSecond),
            remote.Bandwidth.RtcpSenders ?? SumOf(remote, static b => b.RtcpSenders),
            remote.Bandwidth.RtcpReceivers ?? SumOf(remote, static b => b.RtcpReceivers)
        );
    }

    private void Send(bool goodbye)
    {
        var packet = new OutgoingRtcp(ReportCapacity);
        packet.Advance(Write(packet.Free, goodbye, out int reporting));
        _ = channel.SendAsync(packet, "report", CancellationToken.None, reporting);
    }

    private int Write(Span<byte> destination, bool goodbye, out int reporting)
    {
        long now = core.Clock.Micros;
        ulong ntp = core.Clock.NtpAt(now);
        uint reportingSsrc = core.Streams.ReportingSsrc;
        (
            ImmutableArray<(uint Ssrc, SentStream Stream)> senders,
            ImmutableArray<RtcpReportBlock> blocks
        ) = sources.Report(now);
        int offset = 0;
        reporting = senders.Length;

        // The receiving source reports too, as the member it is (RFC 8108 section 5.1), and its report carries
        // the reception blocks; otherwise the first sender's does, and the others report only themselves.
        if (!senders.Any(s => s.Ssrc == reportingSsrc))
        {
            offset += new RtcpReceiverReport(reportingSsrc, blocks).Write(destination);
            blocks = [];
            reporting++;
        }

        foreach ((uint ssrc, SentStream stream) in senders)
        {
            offset += new RtcpSenderReport(
                ssrc,
                ntp,
                stream.TimestampAt(now),
                (uint)stream.Packets,
                (uint)stream.Octets,
                blocks
            ).Write(destination[offset..]);
            blocks = [];
        }

        uint[] described =
        [
            reportingSsrc,
            .. senders
                .Select(static s => s.Ssrc)
                .Where(s => s != reportingSsrc)
                .Take(MaximumSources - 1),
        ];
        offset += RtcpSourceDescription.Write(
            destination[offset..],
            [.. described.Select(sections.Describe)],
            core.Cname
        );
        return goodbye
            ? offset + RtcpSourceDescription.WriteGoodbye(destination[offset..], described)
            : offset;
    }
}
