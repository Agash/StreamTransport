using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Agash.StreamTransport.Stun;

namespace Agash.StreamTransport.WebRtc.Turn;

/// <summary>
/// What goes around a datagram on its way to the relay: a ChannelData header once the peer has a channel (RFC 8656
/// section 12.4), and a Send indication until then (section 11.4).
/// </summary>
internal static class TurnFraming
{
    // A channel number and a length; the type and length of a STUN attribute.
    private const int ChannelDataHeader = 4;
    private const int AttributeHeader = 4;

    /// <summary>The bytes in front of the data.</summary>
    /// <param name="channel">The peer's channel, if it has one.</param>
    /// <param name="peer">The peer.</param>
    /// <returns>Their number.</returns>
    public static int HeaderLength(ushort? channel, IPEndPoint peer) =>
        channel is not null
            ? ChannelDataHeader
            : StunHeader.Length
                + AttributeHeader
                + (peer.AddressFamily == AddressFamily.InterNetworkV6 ? 20 : 8)
                + AttributeHeader;

    /// <summary>
    /// The bytes after the data: a STUN attribute ends at a multiple of four. ChannelData is only padded on a byte
    /// stream, by the connection.
    /// </summary>
    /// <param name="channel">The peer's channel, if it has one.</param>
    /// <param name="length">The length of the data.</param>
    /// <returns>Their number.</returns>
    public static int PaddingLength(ushort? channel, int length) =>
        channel is null ? (4 - (length & 3)) & 3 : 0;

    /// <summary>Writes the header and padding around data that is in place.</summary>
    /// <param name="frame">The header's room, the data and the padding's room.</param>
    /// <param name="channel">The peer's channel, if it has one.</param>
    /// <param name="peer">The peer.</param>
    /// <param name="length">The length of the data.</param>
    public static void Write(Span<byte> frame, ushort? channel, IPEndPoint peer, int length)
    {
        if (channel is { } number)
        {
            BinaryPrimitives.WriteUInt16BigEndian(frame, number);
            BinaryPrimitives.WriteUInt16BigEndian(frame[2..], (ushort)length);
            return;
        }

        // The header and XOR-PEER-ADDRESS through the writer, the DATA attribute's header by hand, and the message
        // length set to cover it.
        int header = HeaderLength(channel, peer);
        Span<byte> id = stackalloc byte[StunHeader.TransactionIdLength];
        RandomNumberGenerator.Fill(id);
        StunMessageWriter writer = new(
            frame[..(header - AttributeHeader)],
            StunMessageClass.Indication,
            StunMethod.Send,
            id
        );
        writer.AddXorAddress(StunAttributeType.XorPeerAddress, peer);
        BinaryPrimitives.WriteUInt16BigEndian(
            frame[(header - AttributeHeader)..],
            (ushort)StunAttributeType.Data
        );
        BinaryPrimitives.WriteUInt16BigEndian(frame[(header - 2)..], (ushort)length);
        frame[(header + length)..].Clear();
        BinaryPrimitives.WriteUInt16BigEndian(
            frame[2..],
            (ushort)(frame.Length - StunHeader.Length)
        );
    }
}
