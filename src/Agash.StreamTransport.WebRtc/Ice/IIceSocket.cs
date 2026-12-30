using System.Collections.Immutable;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice.Sockets;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>
/// A bound datagram endpoint the <see cref="IceAgent"/> sends checks/media over and receives on. Abstracting
/// it (rather than using <see cref="Socket"/> directly) lets tests drive ICE - candidate switching, path
/// failover - over an in-memory network deterministically, with no real sockets or wall-clock timing.
/// </summary>
public interface IIceSocket : IDisposable
{
    /// <summary>The local address/port this socket is bound to.</summary>
    IPEndPoint LocalEndPoint { get; }

    /// <summary>Sends a datagram to <paramref name="destination"/>, marked as given.</summary>
    /// <param name="data">The datagram.</param>
    /// <param name="destination">Where it goes.</param>
    /// <param name="marking">
    /// Its traffic class: the DSCP (RFC 8837), and the ECN codepoint, ECT only for media on a validated path,
    /// never for STUN, DTLS or RTCP (RFC 6679 section 7.3.1). A socket that cannot mark sends it unmarked.
    /// </param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>A task that completes when the datagram is handed to the network.</returns>
    ValueTask SendAsync(
        ReadOnlyMemory<byte> data,
        IPEndPoint destination,
        IpMarking marking,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Sends <paramref name="length"/> bytes at <paramref name="offset"/> of <paramref name="buffer"/>,
    /// where the bytes before the datagram, and up to <see cref="IceAgent.SendTailroom"/> after it, are
    /// free: a socket that wraps datagrams (a TURN relay) writes its framing there instead of copying.
    /// </summary>
    /// <param name="buffer">The buffer, the datagram inside it.</param>
    /// <param name="offset">Where the datagram starts.</param>
    /// <param name="length">The datagram's length.</param>
    /// <param name="destination">Where to.</param>
    /// <param name="marking">Its DSCP and ECN codepoint.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>A task that completes when the datagram is handed over.</returns>
    ValueTask SendInPlaceAsync(
        Memory<byte> buffer,
        int offset,
        int length,
        IPEndPoint destination,
        IpMarking marking,
        CancellationToken cancellationToken
    ) => SendAsync(buffer.Slice(offset, length), destination, marking, cancellationToken);

    /// <summary>Receive the next datagram into <paramref name="buffer"/>.</summary>
    ValueTask<IceReceiveResult> ReceiveAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken
    );
}
