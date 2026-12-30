using System.Buffers.Binary;
using System.Collections.Immutable;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>A repair's FEC header, read.</summary>
/// <param name="HeaderBits">P, X and CC recovery.</param>
/// <param name="MarkerAndPayloadType">M and PT recovery.</param>
/// <param name="Length">Length recovery.</param>
/// <param name="Timestamp">TS recovery.</param>
/// <param name="SequenceBase">The lowest protected sequence number.</param>
/// <param name="Mask">The protected offsets, bit 127 for offset 0.</param>
/// <param name="HeaderLength">Where the parity starts.</param>
internal readonly record struct RepairHeader(
    byte HeaderBits,
    byte MarkerAndPayloadType,
    ushort Length,
    uint Timestamp,
    ushort SequenceBase,
    UInt128 Mask,
    int HeaderLength
);
