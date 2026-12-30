using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;
using Agash.StreamTransport.WebRtc.Sdp;
using Agash.StreamTransport.WebRtc.Turn;

namespace Agash.StreamTransport.WebRtc;

/// <summary>
/// The outcome of offer/answer for one media section: the codecs both peers agreed on, most preferred
/// first and in the offerer's payload types, and the SSRC this endpoint sends with. Each side describes
/// the codecs itself (RFC 3264): <see cref="Codecs"/> holds this endpoint's format parameters, which
/// describe what it sends, and <see cref="RemoteCodecs"/> the peer's, which describe what it sends.
/// </summary>
/// <param name="Kind">Audio or video.</param>
/// <param name="Mid">The media identification tag.</param>
/// <param name="LocalSsrc">The SSRC this endpoint sends with.</param>
/// <param name="Codecs">The agreed codecs as this endpoint described them.</param>
/// <param name="RemoteCodecs">The same codecs, in the same order, as the peer described them.</param>
public sealed record NegotiatedMediaInfo(
    SdpMediaKind Kind,
    string Mid,
    uint LocalSsrc,
    ImmutableArray<SdpCodec> Codecs,
    ImmutableArray<SdpCodec> RemoteCodecs
)
{
    /// <summary>
    /// The most RTP this endpoint may send on the section, in bits per second, as the peer's
    /// <c>b=TIAS</c> or <c>b=AS</c> sets it (RFC 8829 section 5.10); null for no limit.
    /// </summary>
    public long? SendLimitBitsPerSecond { get; init; }

    /// <summary>The track the peer sends on the section (<c>a=msid</c>); null when it names none.</summary>
    public MediaTrackIdentity? RemoteTrack { get; init; }

    /// <summary>The peer's RTCP CNAME for the section's source (RFC 3550 section 6.5.1); null when unsaid.</summary>
    public string? RemoteCname { get; init; }
}
