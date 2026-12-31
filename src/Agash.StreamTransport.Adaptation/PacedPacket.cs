using System.Buffers;
using System.Diagnostics.CodeAnalysis;

namespace Agash.StreamTransport.Adaptation;

/// <summary>A packet waiting at the <see cref="Pacer"/>.</summary>
/// <param name="Buffer">
/// The packet, at the start of a buffer rented from <see cref="ArrayPool{T}.Shared"/>. The pacer owns it
/// from enqueue and returns it after the send callback. The buffer may be larger than the packet, so a
/// transport can protect it in place.
/// </param>
/// <param name="Length">The packet's length.</param>
/// <param name="Class">What it carries.</param>
[SuppressMessage(
    "Performance",
    "CA1819",
    Justification = "The pooled buffer itself is handed on, to be sent and returned."
)]
public readonly record struct PacedPacket(byte[] Buffer, int Length, TrafficClass Class)
{
    /// <summary>
    /// Gets or initializes where the packet starts in <see cref="Buffer"/>. The bytes before it are free for a transport to
    /// write its own header into, so the packet goes out without a copy (a TURN relay's ChannelData).
    /// </summary>
    public int Offset { get; init; }

    /// <summary>Gets or initializes where the packet says when it left the pacer; null when it does not.</summary>
    public PacerExitMark? ExitMark { get; init; }

    /// <summary>Gets the packet's bytes.</summary>
    public Memory<byte> Packet => Buffer.AsMemory(Offset, Length);
}
