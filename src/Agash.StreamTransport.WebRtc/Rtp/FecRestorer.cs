using System.Buffers.Binary;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// Restores the peer's lost packets from its FlexFEC repairs (RFC 8627): it keeps the newest protected packets and
/// rebuilds a single missing one per group. Not thread-safe: packets arrive one at a time.
/// </summary>
internal sealed class FecRestorer
{
    /// <summary>The largest packet it restores.</summary>
    public const int MaximumPacketLength = RtpPacket.FixedHeaderLength + SlotBytes;

    // The newest protected packets, a slot per sequence number modulo 256, each slot's buffer reused: no allocation
    // per packet.
    private const int Slots = 256;
    private const int SlotBytes = 1500;

    private readonly byte[][] _bodies = new byte[Slots][];
    private readonly FecSourcePacket?[] _packets = new FecSourcePacket?[Slots];
    private FecReceiver? _agreed;

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreed">The agreement; null for none.</param>
    public void Apply(FecReceiver? agreed) => Volatile.Write(ref _agreed, agreed);

    /// <summary>Whether a stream carries the peer's repairs.</summary>
    /// <param name="ssrc">The stream.</param>
    /// <returns>Whether it does.</returns>
    public bool IsRepair(uint ssrc) => Volatile.Read(ref _agreed)?.FecSsrc == ssrc;

    /// <summary>Keeps a protected packet, so a later repair can restore a neighbour.</summary>
    /// <param name="ssrc">Its stream.</param>
    /// <param name="packet">The packet, as it was sent.</param>
    public void Keep(uint ssrc, ReadOnlySpan<byte> packet)
    {
        ReadOnlySpan<byte> body = packet[RtpPacket.FixedHeaderLength..];
        if (Volatile.Read(ref _agreed)?.ProtectedSsrc != ssrc || body.Length > SlotBytes)
        {
            return;
        }

        ushort sequence = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
        int slot = sequence % Slots;
        byte[] buffer = _bodies[slot] ??= new byte[SlotBytes];
        body.CopyTo(buffer);
        _packets[slot] = new FecSourcePacket(
            sequence,
            (byte)(packet[0] & 0x3F),
            packet[1],
            BinaryPrimitives.ReadUInt32BigEndian(packet[4..]),
            buffer.AsMemory(0, body.Length)
        );
    }

    /// <summary>
    /// Restores a packet from a repair: the recovered fields and the protected SSRC in the fixed header, the
    /// recovered bytes right after it, so it parses as the packet that was lost.
    /// </summary>
    /// <param name="repair">The repair packet.</param>
    /// <param name="body">Its payload.</param>
    /// <param name="destination">Where it goes, <see cref="MaximumPacketLength"/> bytes.</param>
    /// <param name="length">Its length.</param>
    /// <returns>Whether one was restored.</returns>
    public bool TryRestore(
        ReadOnlySpan<byte> repair,
        ReadOnlySpan<byte> body,
        Span<byte> destination,
        out int length
    )
    {
        // A repair names what it protects in its CSRC list (section 4.2.1); one that does not name the kept
        // stream is not for it.
        length = 0;
        if (
            Volatile.Read(ref _agreed) is not { } agreed
            || !Names(repair, agreed.ProtectedSsrc)
            || !FlexFec.TryRecover(
                body,
                Kept,
                destination[RtpPacket.FixedHeaderLength..],
                out FecRecoveredPacket restored
            )
        )
        {
            return false;
        }

        destination[0] = (byte)(0x80 | (restored.HeaderBits & 0x3F));
        destination[1] = restored.MarkerAndPayloadType;
        BinaryPrimitives.WriteUInt16BigEndian(destination[2..], restored.SequenceNumber);
        BinaryPrimitives.WriteUInt32BigEndian(destination[4..], restored.Timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(destination[8..], agreed.ProtectedSsrc);
        length = RtpPacket.FixedHeaderLength + restored.BodyLength;
        return true;
    }

    private static bool Names(ReadOnlySpan<byte> repair, uint ssrc)
    {
        int count = repair[0] & 0x0F;
        for (int i = 0; i < count; i++)
        {
            int at = RtpPacket.FixedHeaderLength + (i * 4);
            if (
                at + 4 <= repair.Length
                && BinaryPrimitives.ReadUInt32BigEndian(repair[at..]) == ssrc
            )
            {
                return true;
            }
        }

        return false;
    }

    private FecSourcePacket? Kept(ushort sequence) =>
        _packets[sequence % Slots] is { } packet && packet.SequenceNumber == sequence
            ? packet
            : null;
}
