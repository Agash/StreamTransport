using System.Collections.Immutable;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>
/// The codecs of an answered section: the offered ones this side supports too, with the offerer's payload types
/// and preference order, each described with this side's format parameters and feedback (RFC 3264 section 6.1).
/// </summary>
/// <param name="Offered">The peer's side of each pair.</param>
/// <param name="Answered">This side's, in the same order.</param>
internal sealed record AnswerCodecs(
    ImmutableArray<SdpCodec> Offered,
    ImmutableArray<SdpCodec> Answered
)
{
    /// <summary>Matches an offered section's codecs with a line's.</summary>
    /// <param name="offered">The offered codecs.</param>
    /// <param name="line">This side's line.</param>
    /// <param name="formats">The payload formats, which say which parameters must agree.</param>
    /// <returns>The pairs; empty when there is no codec in common.</returns>
    public static AnswerCodecs Match(
        ImmutableArray<SdpCodec> offered,
        MediaLine line,
        RtpPayloadFormatRegistry formats
    )
    {
        ImmutableArray<SdpCodec>.Builder theirs = ImmutableArray.CreateBuilder<SdpCodec>();
        ImmutableArray<SdpCodec>.Builder ours = ImmutableArray.CreateBuilder<SdpCodec>();
        foreach (SdpCodec remote in offered)
        {
            // RFC 5761 section 4: with RTCP multiplexed, 64 to 95 are not payload types.
            if (Rtx.IsRtx(remote) || remote.PayloadType is >= 64 and <= 95)
            {
                continue;
            }

            // One payload type per codec: a browser offers several of each (H.264 profiles and packetization
            // modes), and the first that matches is the one used.
            SdpCodec local = line.Codecs.FirstOrDefault(c =>
                !Rtx.IsRtx(c) && AreSame(c, remote, formats) && !ours.Any(a => SameName(a, c))
            );
            if (local.EncodingName is null)
            {
                continue;
            }

            // RFC 4585 section 4.2: the answer adds no feedback the offer did not list.
            theirs.Add(remote);
            ours.Add(
                local with
                {
                    PayloadType = remote.PayloadType,
                    RtcpFeedback =
                    [
                        .. local.RtcpFeedback.Where(fb =>
                            remote.RtcpFeedback.Contains(fb, StringComparer.OrdinalIgnoreCase)
                        ),
                    ],
                }
            );
        }

        // Retransmission for each answered codec the offer pairs with an rtx codec (RFC 4588), when this side
        // retransmits on the line or takes the peer's retransmissions.
        if (line.RtxSsrc is not null || line.Codecs.Any(Rtx.IsRtx))
        {
            for (int i = 0, primaries = ours.Count; i < primaries; i++)
            {
                int primary = ours[i].PayloadType;
                if (
                    offered.FirstOrDefault(c => Rtx.Repairs(c) == primary) is
                    { EncodingName: not null } repair
                )
                {
                    theirs.Add(repair);
                    ours.Add(Rtx.For(repair.PayloadType, primary));
                }
            }
        }

        return new AnswerCodecs(theirs.DrainToImmutable(), ours.DrainToImmutable());
    }

    // The same codec: name and clock rate, and the parameters its payload format says must agree (for H.264 the
    // packetization mode, RFC 6184 section 8.1).
    private static bool AreSame(
        SdpCodec local,
        SdpCodec remote,
        RtpPayloadFormatRegistry formats
    ) =>
        SameName(local, remote)
        && local.ClockRate == remote.ClockRate
        && (
            !formats.TryGet(local.EncodingName, out RtpPayloadFormat? format)
            || format.AreCompatible(local.FormatParameters, remote.FormatParameters)
        );

    private static bool SameName(SdpCodec a, SdpCodec b) =>
        string.Equals(a.EncodingName, b.EncodingName, StringComparison.OrdinalIgnoreCase);
}
