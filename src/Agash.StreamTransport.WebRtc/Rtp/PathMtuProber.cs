using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Congestion;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Sdp;
using Agash.StreamTransport.WebRtc.Srtp;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// Sends the probes path MTU discovery asks for (RFC 8899). A probe is an RTX retransmission of a recent media
/// packet padded up to the size under test (section 4.1, probing with application data and padding): the receiver
/// takes it as a duplicate and drops it, as it does libwebrtc's padding on the RTX stream. Probing needs RTX and
/// congestion control feedback agreed with the peer; without them media stays at the base size.
/// </summary>
/// <remarks>
/// A probe is an ordinary sent packet of class <see cref="TrafficClass.Probe"/>, as QUIC treats its PMTU probes (RFC
/// 9000 section 14.4): the pacer sends it after all media, as libwebrtc's pacer sends padding last; the congestion
/// window governs it and counts it in flight. Only its loss is set apart: a probe lost to its size is no sign of
/// congestion (RFC 8899 section 3, item 7), so the controller, the ECN check and the loss rate pass over it.
/// </remarks>
/// <param name="searches">What to probe.</param>
/// <param name="retransmitter">The packets to build probes from.</param>
/// <param name="sequencer">Transport-wide numbering, which makes a probe longer.</param>
/// <param name="secure">The keys, whose overhead counts in a probe's size.</param>
/// <param name="clock">The connection's clock.</param>
/// <param name="queue">Takes a packet to send.</param>
internal sealed class PathMtuProber(
    PathMtuSearches searches,
    Retransmitter retransmitter,
    TransportSequencer sequencer,
    DtlsSrtpTransport secure,
    ConnectionClock clock,
    Action<PacedPacket> queue
)
{
    // RTP padding: a count octet holds at most this many bytes, which caps how far a probe reaches beyond the
    // packet it is built from.
    private const int MaxRtpPadding = 255;

    // How many of a stream's newest packets a probe may be built from.
    private const int SourceWindow = 32;

    private volatile bool _hasFeedback;

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreement">The agreement.</param>
    public void Apply(SessionAgreement agreement) => _hasFeedback = agreement.HasCongestionFeedback;

    /// <summary>Sends a probe when the search wants one and a packet to build it from is at hand.</summary>
    public void OnTick()
    {
        if (!_hasFeedback || secure.Keys is not { } keys)
        {
            return;
        }

        Span<byte> held = stackalloc byte[RtpSendHistory.MaximumPacketLength];
        if (
            !retransmitter.TryCopyLargestRecent(
                SourceWindow,
                held,
                out int heldLength,
                out RtxSender? rtx,
                out byte payloadType
            )
        )
        {
            return;
        }

        ReadOnlySpan<byte> original = held[..heldLength];
        if (!RtpPacket.TryParse(original, out _, out ReadOnlySpan<byte> payload))
        {
            return;
        }

        // What the retransmission measures before padding: the original's header and payload, its sequence number,
        // and at most the transport-wide sequence number stamped on.
        int overhead = keys.ProtectionOverhead;
        int unpadded =
            RtpPacket.HeaderLength(original)
            + Retransmitter.OriginalSequenceLength
            + payload.Length
            + (sequencer.IsActive ? TransportSequencer.Room : 0);
        if (searches.TakeProbe(clock.Now, unpadded + MaxRtpPadding + overhead) is not { } size)
        {
            return;
        }

        if (
            Retransmitter.Wrap(original, rtx, payloadType, MaxRtpPadding, out int length)
            is not { } buffer
        )
        {
            searches.OnProbeAbandoned();
            return;
        }

        queue(
            new PacedPacket(
                buffer,
                Pad(buffer.AsSpan(IceAgent.SendHeadroom), length, size - overhead),
                TrafficClass.Probe
            )
            {
                Offset = IceAgent.SendHeadroom,
            }
        );
    }

    // Pads a probe to exactly the size asked, before protection, less what the transport-wide sequence number adds
    // as it leaves. Media keeps within the confirmed size, so the padding is at least one octet; were it not, the
    // probe would only test a larger size than asked, which confirms that one too.
    private int Pad(Span<byte> probe, int length, int size)
    {
        int padding = Math.Clamp(
            size - length - sequencer.GrowthOf(probe[..length]),
            1,
            MaxRtpPadding
        );

        // RFC 3550 section 5.1: the P bit, then padding whose last octet counts it.
        probe[0] |= 0x20;
        probe.Slice(length, padding - 1).Clear();
        probe[length + padding - 1] = (byte)padding;
        return length + padding;
    }
}
