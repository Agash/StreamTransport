using System.Buffers.Binary;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// RTP retransmission (RFC 4588): a retransmitted packet goes out on a stream of its own, with its own SSRC,
/// payload type and sequence numbers. Its payload is the original sequence number (OSN, 2 octets) and the
/// original payload; everything else in the header, CSRC list and extensions included, is the original's
/// (section 4). The receiver turns it back into the original packet.
/// </summary>
internal static class RtxStream
{
    // The original sequence number, the retransmission payload header.
    private const int OriginalSequenceLength = 2;

    /// <summary>Wraps an RTP packet as its retransmission, without the padding it may have.</summary>
    /// <param name="originalRtp">The original packet.</param>
    /// <param name="destination">Where the retransmission goes: 2 octets longer than the original.</param>
    /// <param name="rtxPayloadType">The payload type paired with the original's.</param>
    /// <param name="rtxSsrc">The retransmission stream's SSRC.</param>
    /// <param name="rtxSequence">Its next sequence number.</param>
    /// <param name="length">The retransmission's length.</param>
    /// <returns>False when the original is not a well-formed RTP packet.</returns>
    public static bool TryWrap(
        ReadOnlySpan<byte> originalRtp,
        Span<byte> destination,
        byte rtxPayloadType,
        uint rtxSsrc,
        ushort rtxSequence,
        out int length
    )
    {
        length = 0;
        if (
            !RtpPacket.TryParse(
                originalRtp,
                out RtpHeader original,
                out ReadOnlySpan<byte> originalPayload
            )
        )
        {
            return false;
        }

        int at = WriteHeader(originalRtp, destination, rtxPayloadType, rtxSequence, rtxSsrc);
        BinaryPrimitives.WriteUInt16BigEndian(destination[at..], original.SequenceNumber);
        at += OriginalSequenceLength;
        originalPayload.CopyTo(destination[at..]);
        length = at + originalPayload.Length;
        return true;
    }

    /// <summary>Turns a retransmission back into the original packet.</summary>
    /// <param name="rtxRtp">The retransmission.</param>
    /// <param name="destination">Where the original goes; it is shorter than the retransmission.</param>
    /// <param name="originalPayloadType">The payload type paired with the retransmission's.</param>
    /// <param name="originalSsrc">The SSRC of the stream it repairs.</param>
    /// <param name="length">The original's length.</param>
    /// <returns>False when it is not a well-formed retransmission, or one of padding alone.</returns>
    public static bool TryUnwrap(
        ReadOnlySpan<byte> rtxRtp,
        Span<byte> destination,
        byte originalPayloadType,
        uint originalSsrc,
        out int length
    )
    {
        length = 0;
        if (
            !RtpPacket.TryParse(rtxRtp, out _, out ReadOnlySpan<byte> rtxPayload)
            || rtxPayload.Length < OriginalSequenceLength
        )
        {
            return false;
        }

        ushort originalSequence = BinaryPrimitives.ReadUInt16BigEndian(rtxPayload);
        int at = WriteHeader(
            rtxRtp,
            destination,
            originalPayloadType,
            originalSequence,
            originalSsrc
        );
        rtxPayload[OriginalSequenceLength..].CopyTo(destination[at..]);
        length = at + rtxPayload.Length - OriginalSequenceLength;
        return true;
    }

    // The packet's whole header under another payload type, sequence number and SSRC, and without its padding.
    private static int WriteHeader(
        ReadOnlySpan<byte> packet,
        Span<byte> destination,
        byte payloadType,
        ushort sequence,
        uint ssrc
    )
    {
        int length = RtpPacket.HeaderLength(packet);
        packet[..length].CopyTo(destination);
        destination[0] &= 0xDF; // P = 0
        destination[1] = (byte)((packet[1] & 0x80) | (payloadType & 0x7F));
        BinaryPrimitives.WriteUInt16BigEndian(destination[2..], sequence);
        BinaryPrimitives.WriteUInt32BigEndian(destination[8..], ssrc);
        return length;
    }
}
