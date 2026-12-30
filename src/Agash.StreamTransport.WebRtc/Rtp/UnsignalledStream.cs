using System.Collections.Frozen;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>A section whose peer named no SSRCs, and what its packets have shown of them.</summary>
/// <param name="Mid">The section's identification tag.</param>
/// <param name="OriginalPayloadTypes">The media payload type for each rtx payload type.</param>
/// <param name="Nack">Whether NACK was agreed for it.</param>
/// <param name="MediaSsrc">The media stream, once learned.</param>
/// <param name="RtxLearned">Whether the retransmission stream was learned.</param>
internal sealed record UnsignalledStream(
    string Mid,
    FrozenDictionary<byte, byte> OriginalPayloadTypes,
    bool Nack,
    uint? MediaSsrc = null,
    bool RtxLearned = false
);
