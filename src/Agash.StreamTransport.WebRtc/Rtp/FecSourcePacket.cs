using System.Buffers.Binary;
using System.Collections.Immutable;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>A source RTP packet a FEC repair packet protects: the recovery-relevant header fields + the bytes after the fixed 12-byte header.</summary>
/// <param name="SequenceNumber">RTP sequence number.</param>
/// <param name="HeaderBits">The P, X and CC fields: the low six bits of the RTP header's first octet.</param>
/// <param name="MarkerAndPayloadType">The RTP header's second octet: the marker bit and the payload type.</param>
/// <param name="Timestamp">RTP timestamp.</param>
/// <param name="BodyAfterHeader">Everything after the fixed 12-byte RTP header (CSRC/extensions/payload).</param>
public readonly record struct FecSourcePacket(
    ushort SequenceNumber,
    byte HeaderBits,
    byte MarkerAndPayloadType,
    uint Timestamp,
    ReadOnlyMemory<byte> BodyAfterHeader
);
