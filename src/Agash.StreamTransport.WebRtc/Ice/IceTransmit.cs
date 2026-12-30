using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Agash.StreamTransport.Stun;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>A datagram the state machine wants sent.</summary>
/// <param name="Local">The local endpoint to send from, by the handle it was added with.</param>
/// <param name="Destination">Where to send it.</param>
/// <param name="Buffer">The buffer the datagram is in, from its start.</param>
/// <param name="Length">The datagram's length.</param>
/// <param name="Pooled">Whether the buffer was rented and goes back to the pool once sent.</param>
internal readonly record struct IceTransmit(
    int Local,
    IPEndPoint Destination,
    byte[] Buffer,
    int Length,
    bool Pooled
)
{
    /// <summary>The datagram.</summary>
    public ReadOnlyMemory<byte> Data => Buffer.AsMemory(0, Length);

    /// <summary>A datagram the sender owns for retransmission; the agent leaves it alone.</summary>
    /// <param name="local">The local socket.</param>
    /// <param name="destination">Where it goes.</param>
    /// <param name="message">The datagram, exactly.</param>
    /// <returns>The transmit.</returns>
    public static IceTransmit Owned(int local, IPEndPoint destination, byte[] message) =>
        new(local, destination, message, message.Length, Pooled: false);

    /// <summary>
    /// A datagram written into a buffer rented from <see cref="ArrayPool{T}.Shared"/>; the agent returns it
    /// once it is sent.
    /// </summary>
    /// <param name="local">The local socket.</param>
    /// <param name="destination">Where it goes.</param>
    /// <param name="rented">The rented buffer.</param>
    /// <param name="length">The datagram's length in it.</param>
    /// <returns>The transmit.</returns>
    public static IceTransmit Rented(
        int local,
        IPEndPoint destination,
        byte[] rented,
        int length
    ) => new(local, destination, rented, length, Pooled: true);
}
