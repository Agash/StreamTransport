using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>
/// The H.264 RTP payload format (RFC 6184) in non-interleaved mode (packetization-mode=1), offered as
/// Constrained High and then Constrained Baseline, each at level 5.2 with level asymmetry allowed. A
/// payload type matches a peer's when the packetization mode and the profile agree; the levels may
/// differ, each side receiving up to its own.
/// </summary>
public sealed class H264PayloadFormat : RtpPayloadFormat
{
    internal const int StapA = 24;
    internal const int FuA = 28;

    private const int Idr = 5;
    private const int Sps = 7;
    private const int Pps = 8;

    private H264PayloadFormat() { }

    /// <summary>The format.</summary>
    public static H264PayloadFormat Instance { get; } = new();

    /// <inheritdoc/>
    public override string EncodingName => "H264";

    /// <inheritdoc/>
    public override SdpMediaKind Kind => SdpMediaKind.Video;

    /// <inheritdoc/>
    public override int ClockRate => 90_000;

    /// <inheritdoc/>
    public override ImmutableArray<string?> FormatParameterSets =>
        [
            "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=640c34",
            "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e034",
        ];

    /// <inheritdoc/>
    public override ImmutableArray<string> RtcpFeedback =>
        ["nack", "nack pli", "ccm fir", "ccm tmmbr"];

    /// <inheritdoc/>
    public override RtpPayloadTraits KeyframeRequires =>
        RtpPayloadTraits.SequenceParameters | RtpPayloadTraits.PictureParameters;

    /// <inheritdoc/>
    public override bool AreCompatible(string? local, string? remote) =>
        H264Parameters.PacketizationMode(local) == H264Parameters.PacketizationMode(remote)
        && H264Parameters.Profile(local) is { } profile
        && H264Parameters.Profile(remote) == profile;

    /// <inheritdoc/>
    public override IRtpPacketizer CreatePacketizer() => new H264Packetizer();

    /// <inheritdoc/>
    public override IRtpDepacketizer CreateDepacketizer() => new H264Depacketizer();

    /// <inheritdoc/>
    public override RtpPayloadTraits Inspect(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty)
        {
            return RtpPayloadTraits.None;
        }

        switch (payload[0] & 0x1F)
        {
            case StapA:
                RtpPayloadTraits traits = RtpPayloadTraits.None;
                foreach (ReadOnlySpan<byte> nal in new AggregatedNalUnits(payload[1..]))
                {
                    traits |= Classify(nal[0] & 0x1F);
                }

                return traits;
            case FuA:
                // Only the first fragment names the NAL unit's type.
                return payload.Length >= 2 && (payload[1] & 0x80) != 0
                    ? Classify(payload[1] & 0x1F)
                    : RtpPayloadTraits.None;
            case int type:
                return Classify(type);
        }
    }

    private static RtpPayloadTraits Classify(int nalType) =>
        nalType switch
        {
            Idr => RtpPayloadTraits.Keyframe,
            Sps => RtpPayloadTraits.SequenceParameters | RtpPayloadTraits.SequenceStart,
            Pps => RtpPayloadTraits.PictureParameters,
            _ => RtpPayloadTraits.None,
        };
}
