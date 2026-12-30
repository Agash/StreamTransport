using System.Collections.Immutable;
using Dtls.Core;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>
/// One <c>m=</c> media section of a WebRTC session description, carrying the ICE credentials, DTLS
/// fingerprint + setup role, codecs, and the BUNDLE/rtcp-mux markers a browser requires (JSEP §5.2).
/// </summary>
public sealed record SdpMediaDescription
{
    /// <summary>Gets or initializes the media kind.</summary>
    public required SdpMediaKind Kind { get; init; }

    /// <summary>Gets or initializes the media stream identification tag (<c>a=mid</c>), also the BUNDLE tag.</summary>
    public required string Mid { get; init; }

    /// <summary>Gets or initializes the direction.</summary>
    public SdpDirection Direction { get; init; } = SdpDirection.SendRecv;

    /// <summary>
    /// Gets or initializes a value indicating whether the section is rejected: port 0 on its m-line, as an answerer declines a section it
    /// shares no codec with (RFC 3264 section 6). A rejected section carries no media.
    /// </summary>
    public bool Rejected { get; init; }

    /// <summary>Gets or initializes the offered/answered codecs in preference order.</summary>
    public required ImmutableArray<SdpCodec> Codecs { get; init; }

    /// <summary>Gets or initializes the ICE username fragment (<c>a=ice-ufrag</c>).</summary>
    public required string IceUfrag { get; init; }

    /// <summary>Gets or initializes the ICE password (<c>a=ice-pwd</c>).</summary>
    public required string IcePwd { get; init; }

    /// <summary>
    /// Gets or initializes the DTLS certificate fingerprints (<c>a=fingerprint</c>, RFC 8122 section 5.1): one or more, of
    /// one or more hash functions; the peer's certificate has to match one using the strongest.
    /// </summary>
    public required ImmutableArray<DtlsFingerprint> Fingerprints { get; init; }

    /// <summary>
    /// Gets or initializes the DTLS association's identifier on this side (<c>a=tls-id</c>, RFC 8842 section 4), on the
    /// section carrying the transport; null when not signalled.
    /// </summary>
    public string? TlsId { get; init; }

    /// <summary>Gets or initializes the DTLS setup role (<c>a=setup</c>).</summary>
    public SdpSetup Setup { get; init; } = SdpSetup.ActPass;

    /// <summary>Gets or initializes a value indicating whether RTP and RTCP are multiplexed on one port (<c>a=rtcp-mux</c>); always true here.</summary>
    public bool RtcpMux { get; init; } = true;

    /// <summary>
    /// Gets or initializes a value indicating whether RTCP may only share the RTP port (<c>a=rtcp-mux-only</c>, RFC 8858); an offer's attribute,
    /// never written in an answer (section 4.3).
    /// </summary>
    public bool RtcpMuxOnly { get; init; }

    /// <summary>
    /// Gets or initializes the transport protocol of the <c>m=</c> line; an answer repeats the offer's (RFC 3264 section 6).
    /// </summary>
    public string Protocol { get; init; } = "UDP/TLS/RTP/SAVPF";

    /// <summary>Gets a value indicating whether the section carries RTP; a data channel's does not.</summary>
    public bool IsRtp => Protocol.Contains("RTP", StringComparison.Ordinal);

    /// <summary>
    /// Gets or initializes the <c>m=</c> line's formats as written, for a section whose formats are not RTP payload types
    /// (a data channel's <c>webrtc-datachannel</c>); empty for RTP sections, which list
    /// <see cref="Codecs"/>.
    /// </summary>
    public ImmutableArray<string> Formats { get; init; } = [];

    /// <summary>
    /// Gets or initializes a value indicating whether the endpoint receives RTP with encrypted header extensions and CSRCs (<c>a=cryptex</c>, RFC 9335
    /// section 4), at media level or for the whole description at session level.
    /// </summary>
    public bool Cryptex { get; init; }

    /// <summary>
    /// Gets or initializes a value indicating whether the section is <c>a=bundle-only</c> (RFC 9143 section 6): port 0 without being rejected, to
    /// be used only within the BUNDLE group.
    /// </summary>
    public bool BundleOnly { get; init; }

    /// <summary>
    /// Gets or initializes a value indicating whether RTCP may be sent as single feedback packets instead of compound reports (<c>a=rtcp-rsize</c>,
    /// RFC 5506); offered always, in effect when both sides list it.
    /// </summary>
    public bool RtcpReducedSize { get; init; } = true;

    /// <summary>
    /// Gets or initializes a value indicating whether RFC 8888 congestion-control feedback is used: <c>a=rtcp-fb:* ack ccfb</c>, which covers every
    /// payload type in the section, FEC and retransmission included (RFC 8888 section 6). Offered always.
    /// </summary>
    public bool CongestionControlFeedback { get; init; } = true;

    /// <summary>
    /// Gets or initializes the media stream this section's track belongs to (<c>a=msid</c>, RFC 8830): every section a sender
    /// sends names the same stream, which RFC 9725 section 4.4.2 asks of WHIP offers. Null for none.
    /// </summary>
    public string? MediaStreamId { get; init; }

    /// <summary>Gets or initializes the track's identifier in <see cref="MediaStreamId"/>; null for none.</summary>
    public string? TrackId { get; init; }

    /// <summary>
    /// Gets the section's <c>a=msid</c> as an identity; null when the section has none. A stream id of
    /// <c>-</c> is a track in no MediaStream (RFC 8830 section 2).
    /// </summary>
    public MediaTrackIdentity? Track =>
        MediaStreamId is null && TrackId is null
            ? null
            : new MediaTrackIdentity(MediaStreamId == "-" ? null : MediaStreamId, TrackId);

    /// <summary>
    /// Gets or initializes a value indicating whether transport-wide congestion control feedback is offered (<c>a=rtcp-fb:&lt;pt&gt; transport-cc</c>,
    /// with the transport-wide sequence header extension), which browsers send where they do not offer
    /// RFC 8888. Offered always; an answer keeps it only when it does not keep
    /// <see cref="CongestionControlFeedback"/>.
    /// </summary>
    public bool TransportWideFeedback { get; init; } = true;

    /// <summary>
    /// Gets or initializes ECN for this media (<c>a=ecn-capable-rtp:</c>, RFC 6679 section 6.1): the initiation methods in
    /// order of preference, and the optional <c>mode</c> and <c>ect</c> parameters; null when not offered.
    /// </summary>
    public SdpEcnCapability? Ecn { get; init; }

    /// <summary>Gets or initializes the RTP header extensions mapped for this section (<c>a=extmap</c>, RFC 8285).</summary>
    public ImmutableArray<SdpExtension> Extensions { get; init; } = [];

    /// <summary>
    /// Gets or initializes a value indicating whether one- and two-byte extension elements may mix in one packet (<c>a=extmap-allow-mixed</c>,
    /// RFC 8285 section 6).
    /// </summary>
    public bool ExtmapAllowMixed { get; init; }

    /// <summary>Gets or initializes the media SSRC of this section, if announced (<c>a=ssrc</c>).</summary>
    public uint? Ssrc { get; init; }

    /// <summary>
    /// Gets or initializes the SSRC retransmissions of <see cref="Ssrc"/> travel on (RFC 4588), as
    /// <c>a=ssrc-group:FID media rtx</c> pairs them; null when the section announces none.
    /// </summary>
    public uint? RtxSsrc { get; init; }

    /// <summary>
    /// Gets or initializes the SSRC FlexFEC repairs of <see cref="Ssrc"/> travel on (RFC 8627), as
    /// <c>a=ssrc-group:FEC-FR media fec</c> pairs them; null when the section announces none.
    /// </summary>
    public uint? FecSsrc { get; init; }

    /// <summary>
    /// Gets or initializes the SSRCs the media source used before a collision moved it to <see cref="Ssrc"/>
    /// (<c>a=ssrc:... previous-ssrc:</c>, RFC 5576 section 6.2); empty for none.
    /// </summary>
    public ImmutableArray<uint> PreviousSsrcs { get; init; } = [];

    /// <summary>Gets or initializes the RTCP canonical name (<c>a=ssrc ... cname:</c>).</summary>
    public string? Cname { get; init; }

    /// <summary>
    /// Gets or initializes the ICE candidates carried in the section (<c>a=candidate</c>), as a peer that does not trickle
    /// (WHIP, WHEP, an ICE-lite server) sends them.
    /// </summary>
    public ImmutableArray<Ice.IceCandidate> Candidates { get; init; } = [];

    /// <summary>
    /// Gets or initializes the <c>a=candidate</c> values this stack cannot use, as written: mDNS host names (RFC 8839 section
    /// 5.1), TCP candidates and malformed lines. A peer behind an mDNS name is still reached, as a
    /// peer-reflexive candidate, once its checks arrive.
    /// </summary>
    public ImmutableArray<string> IgnoredCandidates { get; init; } = [];

    /// <summary>Gets or initializes the ICE options the section signals (<c>a=ice-options</c>), at session or media level.</summary>
    public Ice.IceOptions IceOptions { get; init; } = Ice.IceOptions.Trickle;

    /// <summary>Gets or initializes a value indicating whether the section says no more candidates follow (<c>a=end-of-candidates</c>).</summary>
    public bool EndOfCandidates { get; init; }

    /// <summary>
    /// Gets or initializes the section's bandwidth lines: in a remote description, <c>TIAS</c> or <c>AS</c> limit what this
    /// side sends on the section (RFC 8829 section 5.10); in a local one, what this side takes.
    /// </summary>
    public SdpBandwidth Bandwidth { get; init; }
}
