using System.Buffers.Binary;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>The RTP header extensions this endpoint understands, by the URI that names each in SDP.</summary>
public static class RtpExtensionUris
{
    /// <summary>When the frame was captured, on the sender's NTP clock (WebRTC abs-capture-time).</summary>
    public const string AbsoluteCaptureTime =
        "http://www.webrtc.org/experiments/rtp-hdrext/abs-capture-time";

    /// <summary>Per-frame sender timing: encode, packetization and pacer exit (WebRTC video-timing).</summary>
    public const string VideoTiming = "http://www.webrtc.org/experiments/rtp-hdrext/video-timing";

    /// <summary>The playout delay the sender asks the receiver to keep within (WebRTC playout-delay).</summary>
    public const string PlayoutDelay = "http://www.webrtc.org/experiments/rtp-hdrext/playout-delay";

    /// <summary>
    /// The transport-wide sequence number transport feedback reports on
    /// (<c>draft-holmer-rmcat-transport-wide-cc-extensions-01</c>).
    /// </summary>
    public const string TransportWideSequence =
        "http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01";

    /// <summary>
    /// The media section a stream belongs to (RFC 9143 section 15.2), which every bundled section maps
    /// (section 9.1).
    /// </summary>
    public const string Mid = "urn:ietf:params:rtp-hdrext:sdes:mid";

    /// <summary>
    /// The level of the audio in the packet (RFC 6464), which WebRTC endpoints implement (RFC 8834 section
    /// 5.2.2).
    /// </summary>
    public const string AudioLevel = "urn:ietf:params:rtp-hdrext:ssrc-audio-level";

    /// <summary>
    /// Coordination of video orientation (3GPP TS 26.114 section 7.4.5), which WebRTC endpoints sending or
    /// receiving video implement (RFC 7742 section 4, RFC 8834 section 5.2.5).
    /// </summary>
    public const string VideoOrientation = "urn:3gpp:video-orientation";

    /// <summary>
    /// The mapping of an extension whose elements travel encrypted (RFC 6904 section 4): the extension's own
    /// URI and attributes follow in the mapping's attributes.
    /// </summary>
    public const string Encrypted = "urn:ietf:params:rtp-hdrext:encrypt";
}
