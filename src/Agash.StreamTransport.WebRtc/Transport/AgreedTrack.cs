using Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>A section's media codec, as both sides describe it, and what carries it.</summary>
/// <param name="Section">The section.</param>
/// <param name="Format">The payload format.</param>
/// <param name="Local">The codec as this side describes it.</param>
/// <param name="Remote">The codec as the peer describes it.</param>
internal sealed record AgreedTrack(
    NegotiatedMediaInfo Section,
    RtpPayloadFormat Format,
    SdpCodec Local,
    SdpCodec Remote
);
