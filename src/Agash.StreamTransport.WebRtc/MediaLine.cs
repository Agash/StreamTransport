using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;
using Agash.StreamTransport.WebRtc.Sdp;
using Agash.StreamTransport.WebRtc.Turn;

namespace Agash.StreamTransport.WebRtc;

/// <summary>A media line a <see cref="PeerConnection"/> offers: its BUNDLE mid, kind, local SSRC, and codecs.</summary>
/// <param name="Mid">The media identification tag.</param>
/// <param name="Kind">Audio or video.</param>
/// <param name="LocalSsrc">The SSRC this endpoint sends with on this line.</param>
/// <param name="Codecs">The codecs to offer, in preference order.</param>
public sealed record MediaLine(
    string Mid,
    SdpMediaKind Kind,
    uint LocalSsrc,
    ImmutableArray<SdpCodec> Codecs
)
{
    /// <summary>
    /// The SSRC this endpoint retransmits the line's media on (RFC 4588), when the peer takes
    /// retransmissions. SRTP forbids nonce reuse, so a lost packet travels again on a distinct SSRC with a
    /// fresh sequence number, never as the original. <see cref="Codecs"/> lists an <c>rtx</c> codec per
    /// media codec (<c>apt=</c> its payload type) for that, and for receiving the peer's retransmissions.
    /// Null retransmits nothing.
    /// </summary>
    public uint? RtxSsrc { get; init; }

    /// <summary>
    /// The SSRC this endpoint sends FlexFEC repairs of the line's media on (RFC 8627), when the peer takes
    /// them: <see cref="Codecs"/> lists the <c>flexfec</c> codec for that, and for receiving the peer's
    /// repairs. Null sends none.
    /// </summary>
    public uint? FecSsrc { get; init; }

    /// <summary>Whether this endpoint sends, receives or both on the line.</summary>
    public SdpDirection Direction { get; init; } = SdpDirection.SendRecv;

    /// <summary>
    /// The most the peer may send on the line, in bits per second of RTP: written as <c>b=TIAS</c>
    /// (RFC 3890) and the <c>b=AS</c> that JSEP derives the same limit from (RFC 8829 section 5.10), on a
    /// line this endpoint receives. Null for no limit.
    /// </summary>
    public long? MaximumReceiveBitsPerSecond { get; init; }
}
