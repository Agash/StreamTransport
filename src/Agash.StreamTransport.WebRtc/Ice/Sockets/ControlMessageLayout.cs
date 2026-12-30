using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>
/// How a system lays out the control messages that travel beside a datagram: a length, a level and a type,
/// then the data, each message starting on a multiple of the alignment. Linux (cmsghdr) and Windows
/// (WSACMSGHDR) count the length in eight bytes, macOS in four; every target is little-endian and 64-bit.
/// </summary>
/// <param name="HeaderSize">The bytes before the data.</param>
/// <param name="Alignment">What each message's start is rounded up to.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ControlMessageLayout(int HeaderSize, int Alignment)
{
    private const int LevelFromEnd = 8;
    private const int TypeFromEnd = 4;

    /// <summary>Gets linux and Windows.</summary>
    public static ControlMessageLayout EightByte { get; } = new(16, 8);

    /// <summary>Gets macOS.</summary>
    public static ControlMessageLayout FourByte { get; } = new(12, 4);

    /// <summary>Gets the bytes a message with one number takes.</summary>
    public int NumberSize => Align(HeaderSize + sizeof(int));

    /// <summary>Writes a message that carries one number.</summary>
    /// <param name="control">Where it goes: <see cref="NumberSize"/> bytes.</param>
    /// <param name="level">The protocol level.</param>
    /// <param name="type">The message's type.</param>
    /// <param name="value">The number.</param>
    public void WriteNumber(Span<byte> control, int level, int type, int value)
    {
        control[..NumberSize].Clear();
        BinaryPrimitives.WriteInt32LittleEndian(control, HeaderSize + sizeof(int));
        BinaryPrimitives.WriteInt32LittleEndian(control[(HeaderSize - LevelFromEnd)..], level);
        BinaryPrimitives.WriteInt32LittleEndian(control[(HeaderSize - TypeFromEnd)..], type);
        BinaryPrimitives.WriteInt32LittleEndian(control[HeaderSize..], value);
    }

    /// <summary>Takes the first message off the front.</summary>
    /// <param name="control">The messages; what follows the first one afterwards.</param>
    /// <param name="message">The message.</param>
    /// <returns>False when there is none, or what is there is not a whole message.</returns>
    public bool TryRead(ref ReadOnlySpan<byte> control, out ControlMessage message)
    {
        message = default;
        if (control.Length < HeaderSize)
        {
            return false;
        }

        // The upper half of an eight-byte length is zero for anything that fits the buffer.
        int length = BinaryPrimitives.ReadInt32LittleEndian(control);
        if (length < HeaderSize || length > control.Length)
        {
            return false;
        }

        message = new ControlMessage(
            BinaryPrimitives.ReadInt32LittleEndian(control[(HeaderSize - LevelFromEnd)..]),
            BinaryPrimitives.ReadInt32LittleEndian(control[(HeaderSize - TypeFromEnd)..]),
            control[HeaderSize..length]
        );
        control = control[Math.Min(Align(length), control.Length)..];
        return true;
    }

    private int Align(int length) => (length + Alignment - 1) & ~(Alignment - 1);
}
