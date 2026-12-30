using System.Buffers;
using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>The AV1 RTP payload format (AOM "RTP Payload Format for AV1"), profile 0 by default.</summary>
public sealed class Av1PayloadFormat : RtpPayloadFormat
{
    private Av1PayloadFormat() { }

    /// <summary>The format.</summary>
    public static Av1PayloadFormat Instance { get; } = new();

    /// <inheritdoc/>
    public override string EncodingName => "AV1";

    /// <inheritdoc/>
    public override SdpMediaKind Kind => SdpMediaKind.Video;

    /// <inheritdoc/>
    public override int ClockRate => 90_000;

    /// <inheritdoc/>
    public override ImmutableArray<string> RtcpFeedback =>
        ["nack", "nack pli", "ccm fir", "ccm tmmbr"];

    /// <inheritdoc/>
    public override RtpPayloadTraits KeyframeRequires => RtpPayloadTraits.SequenceParameters;

    /// <inheritdoc/>
    public override IRtpPacketizer CreatePacketizer() => new Av1Packetizer();

    /// <inheritdoc/>
    public override IRtpDepacketizer CreateDepacketizer() => new Av1Depacketizer();

    /// <inheritdoc/>
    /// <remarks>
    /// The N bit opens a coded video sequence, which starts with a key frame. A sequence header is found
    /// among the elements that begin in the payload.
    /// </remarks>
    public override RtpPayloadTraits Inspect(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty)
        {
            return RtpPayloadTraits.None;
        }

        RtpPayloadTraits traits =
            (payload[0] & 0x08) != 0
                ? RtpPayloadTraits.SequenceStart | RtpPayloadTraits.Keyframe
                : RtpPayloadTraits.None;
        bool continuation = (payload[0] & 0x80) != 0;
        foreach (ReadOnlySpan<byte> element in new Av1Elements(payload))
        {
            if (!continuation && !element.IsEmpty && Obu.TypeOf(element[0]) == Obu.SequenceHeader)
            {
                traits |= RtpPayloadTraits.SequenceParameters;
            }

            continuation = false;
        }

        return traits;
    }
}
