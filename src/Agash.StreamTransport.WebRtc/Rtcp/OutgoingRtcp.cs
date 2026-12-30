using System.Buffers;
using System.Runtime.InteropServices;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Srtp;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>
/// An RTCP packet being written into a pooled buffer, with room before it for a relay's framing and after it
/// for SRTCP's trailer, so it is protected and sent in place. Whoever sends it returns it.
/// </summary>
/// <param name="capacity">The most bytes the packet takes before protection.</param>
[StructLayout(LayoutKind.Auto)]
internal struct OutgoingRtcp(int capacity)
{
    /// <summary>Gets the buffer.</summary>
    public byte[] Buffer { get; } =
        ArrayPool<byte>.Shared.Rent(
            IceAgent.SendHeadroom
                + capacity
                + SrtpSession.MaxRtcpProtectionOverhead
                + IceAgent.SendTailroom
        );

    /// <summary>Gets how many bytes are written.</summary>
    public int Length { get; private set; }

    /// <summary>Gets the packet from its first byte, with the room behind it.</summary>
    public readonly Span<byte> Packet => Buffer.AsSpan(IceAgent.SendHeadroom);

    /// <summary>Gets the room behind what is written.</summary>
    public readonly Span<byte> Free => Packet[Length..];

    /// <summary>Counts bytes written to <see cref="Free"/>.</summary>
    /// <param name="count">How many.</param>
    public void Advance(int count) => Length += count;

    /// <summary>Gives the buffer back to the pool.</summary>
    public readonly void Return() => ArrayPool<byte>.Shared.Return(Buffer);
}
