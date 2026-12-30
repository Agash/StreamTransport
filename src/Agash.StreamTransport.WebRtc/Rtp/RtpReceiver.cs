using System.Buffers;
using Agash.StreamTransport.WebRtc.Rtcp;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// Receives RTP: opens it in place, notes its arrival, and hands media up, whether it arrived, came back as a
/// retransmission (RFC 4588) or was restored from an FEC repair (RFC 8627). Not thread-safe: the ICE agent delivers
/// one datagram at a time.
/// </summary>
/// <param name="core">What the connection shares.</param>
/// <param name="sources">The session's sources, for reception reports.</param>
/// <param name="collisions">SSRC collisions.</param>
/// <param name="feedback">Reports arrivals to the peer's congestion control.</param>
/// <param name="repairs">The retransmission streams.</param>
/// <param name="nacks">Asks for lost packets.</param>
/// <param name="fec">Restores lost packets.</param>
/// <param name="sections">Places each stream in its section.</param>
internal sealed class RtpReceiver(
    ConnectionCore core,
    RtpSources sources,
    SsrcCollisions collisions,
    CongestionFeedbackGenerator feedback,
    RepairStreams repairs,
    NackRequester nacks,
    FecRestorer fec,
    StreamSections sections
)
{
    private RtpExtensionMap _extensions = RtpExtensionMap.None;
    private long _recovered;

    /// <summary>
    /// Raised for each media packet, with its payload in a borrowed buffer that lasts as long as the handler runs.
    /// </summary>
    public event EventHandler<ReceivedRtpPacket>? Received;

    /// <summary>Gets how many packets came back as retransmissions.</summary>
    public long Recovered => Interlocked.Read(ref _recovered);

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreement">The agreement.</param>
    public void Apply(SessionAgreement agreement) =>
        Volatile.Write(ref _extensions, agreement.Extensions);

    /// <summary>Takes a datagram.</summary>
    /// <param name="datagram">The datagram, opened in place.</param>
    /// <param name="ecn">Its ECN field.</param>
    public void Receive(Memory<byte> datagram, byte ecn)
    {
        if (
            !core.Secure.TryUnprotect(datagram.Span, rtcp: false, out int length)
            || !TryParse(datagram[..length], out ReceivedRtpPacket packet)
        )
        {
            return;
        }

        // RFC 3550 section 8.2: the peer sending from one of this side's SSRCs.
        RtpHeader header = packet.Header;
        collisions.Check(header.Ssrc, "the peer sends from it");

        // Congestion feedback and reception reports cover what crossed the wire, so a retransmission counts under
        // the RTX stream's SSRC and sequence number.
        long now = core.Clock.Micros;
        feedback.OnArrival(header, now, ecn);
        sources.OnReceived(header, length, now);
        if (
            repairs.TryRecognize(
                header.Ssrc,
                header.PayloadType,
                out uint mediaSsrc,
                out byte payloadType
            )
        )
        {
            OnRetransmission(datagram.Span[..length], mediaSsrc, payloadType);
        }
        else if (fec.IsRepair(header.Ssrc))
        {
            OnRepair(datagram.Span[..length], packet.Payload.Span);
        }
        else
        {
            fec.Keep(header.Ssrc, datagram.Span[..length]);
            Deliver(packet);
        }
    }

    private bool TryParse(Memory<byte> rtp, out ReceivedRtpPacket packet)
    {
        if (
            !RtpPacket.TryParse(
                rtp.Span,
                Volatile.Read(ref _extensions),
                out RtpHeader header,
                out ReadOnlySpan<byte> payload
            )
        )
        {
            packet = default;
            return false;
        }

        packet = new ReceivedRtpPacket(
            header,
            rtp.Slice(RtpPacket.HeaderLength(rtp.Span), payload.Length)
        );
        return true;
    }

    // The original packet, as if it had never been lost. FEC does not keep it: its header extensions differ from
    // those of the packet the parity was taken from, and every packet restored with it would come out wrong.
    private void OnRetransmission(ReadOnlySpan<byte> rtx, uint mediaSsrc, byte payloadType)
    {
        byte[] original = ArrayPool<byte>.Shared.Rent(rtx.Length);
        try
        {
            if (
                RtxStream.TryUnwrap(rtx, original, payloadType, mediaSsrc, out int length)
                && TryParse(original.AsMemory(0, length), out ReceivedRtpPacket packet)
            )
            {
                _ = Interlocked.Increment(ref _recovered);
                core.Metrics.Retransmissions.Add(1, WebRtcMetrics.Direction("recovered"));
                Deliver(packet);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(original);
        }
    }

    private void OnRepair(ReadOnlySpan<byte> repair, ReadOnlySpan<byte> body)
    {
        byte[] restored = ArrayPool<byte>.Shared.Rent(FecRestorer.MaximumPacketLength);
        try
        {
            if (
                fec.TryRestore(repair, body, restored, out int length)
                && TryParse(restored.AsMemory(0, length), out ReceivedRtpPacket packet)
            )
            {
                core.Metrics.FecPackets.Add(1, WebRtcMetrics.Direction("recovered"));
                fec.Keep(packet.Header.Ssrc, restored.AsSpan(0, length));
                Deliver(packet);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(restored);
        }
    }

    // A stream that fits no section is not decoded (RFC 9143 section 9.2), and nothing is asked for it.
    private void Deliver(ReceivedRtpPacket packet)
    {
        RtpHeader header = packet.Header;
        if (sections.Associate(header) is not { } section)
        {
            return;
        }

        if (repairs.IsRepairable(header.Ssrc))
        {
            nacks.OnReceived(header.Ssrc, header.SequenceNumber);
        }

        Received?.Invoke(this, packet with { Header = header with { Mid = section } });
    }
}
