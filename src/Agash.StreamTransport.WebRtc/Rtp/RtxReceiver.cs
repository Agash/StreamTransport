using System.Collections.Frozen;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>The peer's repairs of one of its media streams (RFC 4588).</summary>
/// <param name="MediaSsrc">The media stream.</param>
/// <param name="OriginalPayloadTypes">The media payload type for each rtx payload type.</param>
internal sealed record RtxReceiver(
    uint MediaSsrc,
    FrozenDictionary<byte, byte> OriginalPayloadTypes
);
