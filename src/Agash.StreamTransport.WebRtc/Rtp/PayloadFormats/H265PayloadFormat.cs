using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>
/// The H.265 RTP payload format (RFC 7798) without decoding order numbers (sprop-max-don-diff=0), Main
/// profile by default.
/// </summary>
public sealed class H265PayloadFormat : RtpPayloadFormat
{
    internal const int AggregationPacket = 48;
    internal const int FragmentationUnit = 49;
    internal const int PaciPacket = 50;
    private const int IrapFirst = 16;
    private const int IrapLast = 23;
    private const int Vps = 32;
    private const int Sps = 33;
    private const int Pps = 34;

    private H265PayloadFormat() { }

    /// <summary>The format.</summary>
    public static H265PayloadFormat Instance { get; } = new();

    /// <inheritdoc/>
    public override string EncodingName => "H265";

    /// <inheritdoc/>
    public override SdpMediaKind Kind => SdpMediaKind.Video;

    /// <inheritdoc/>
    public override int ClockRate => 90_000;

    /// <inheritdoc/>
    public override ImmutableArray<string> RtcpFeedback =>
        ["nack", "nack pli", "ccm fir", "ccm tmmbr"];

    /// <inheritdoc/>
    public override RtpPayloadTraits KeyframeRequires =>
        RtpPayloadTraits.VideoParameters
        | RtpPayloadTraits.SequenceParameters
        | RtpPayloadTraits.PictureParameters;

    /// <inheritdoc/>
    public override IRtpPacketizer CreatePacketizer() => new H265Packetizer();

    /// <inheritdoc/>
    public override IRtpDepacketizer CreateDepacketizer() => new H265Depacketizer();

    /// <inheritdoc/>
    public override RtpPayloadTraits Inspect(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2)
        {
            return RtpPayloadTraits.None;
        }

        switch (NalType(payload[0]))
        {
            case AggregationPacket:
                RtpPayloadTraits traits = RtpPayloadTraits.None;
                foreach (ReadOnlySpan<byte> nal in new AggregatedNalUnits(payload[2..]))
                {
                    traits |= Classify(NalType(nal[0]));
                }

                return traits;
            case FragmentationUnit:
                // Only the first fragment names the NAL unit's type.
                return payload.Length >= 3 && (payload[2] & 0x80) != 0
                    ? Classify(payload[2] & 0x3F)
                    : RtpPayloadTraits.None;
            case int type:
                return Classify(type);
        }
    }

    internal static int NalType(byte header) => (header >> 1) & 0x3F;

    private static RtpPayloadTraits Classify(int nalType) =>
        nalType switch
        {
            >= IrapFirst and <= IrapLast => RtpPayloadTraits.Keyframe,
            Vps => RtpPayloadTraits.VideoParameters | RtpPayloadTraits.SequenceStart,
            Sps => RtpPayloadTraits.SequenceParameters,
            Pps => RtpPayloadTraits.PictureParameters,
            _ => RtpPayloadTraits.None,
        };
}
