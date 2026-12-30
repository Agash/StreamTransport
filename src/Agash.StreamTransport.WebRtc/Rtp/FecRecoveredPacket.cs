using System.Buffers.Binary;
using System.Collections.Immutable;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>A FlexFEC-recovered source packet.</summary>
/// <param name="SequenceNumber">Recovered RTP sequence number (SN base + mask position).</param>
/// <param name="HeaderBits">Recovered P, X and CC fields.</param>
/// <param name="MarkerAndPayloadType">Recovered marker bit and payload type, as the RTP header's second octet.</param>
/// <param name="Timestamp">Recovered RTP timestamp.</param>
/// <param name="BodyLength">
/// The length of the recovered bytes after the fixed 12-byte RTP header, written where the caller asked.
/// </param>
public readonly record struct FecRecoveredPacket(
    ushort SequenceNumber,
    byte HeaderBits,
    byte MarkerAndPayloadType,
    uint Timestamp,
    int BodyLength
);
