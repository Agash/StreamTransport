using System.Collections.Frozen;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>Repairs of one of this side's media streams (RFC 4588).</summary>
/// <param name="Ssrc">The retransmission stream, by the SSRC it was set up with.</param>
/// <param name="PayloadTypes">The rtx payload type for each media payload type.</param>
internal sealed record RtxSender(uint Ssrc, FrozenDictionary<byte, byte> PayloadTypes);
