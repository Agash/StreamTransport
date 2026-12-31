using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;

namespace Agash.StreamTransport.WebRtc.Turn;

/// <summary>
/// The client's link to a TURN server: one STUN message or ChannelData frame per send and per receive.
/// Over UDP that is a datagram; over TCP and TLS the frames are delimited by their own length fields
/// (RFC 8656 section 12.5), and ChannelData is padded to four octets.
/// </summary>
internal abstract class TurnConnection : IDisposable
{
    /// <summary>Gets a value indicating whether the link is a byte stream (TCP or TLS), so requests are not retransmitted.</summary>
    public abstract bool IsReliable { get; }

    /// <summary>Gets the address of this host the link leaves from.</summary>
    public abstract IPAddress LocalAddress { get; }

    /// <summary>Connects to <paramref name="server"/> at one of its resolved addresses.</summary>
    /// <param name="server">The server.</param>
    /// <param name="endpoint">The resolved address to connect to.</param>
    /// <param name="cancellationToken">Cancels connecting.</param>
    /// <returns>The connection.</returns>
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The connection returned owns the socket and its streams; when it cannot be made they are disposed here."
    )]
    public static async Task<TurnConnection> ConnectAsync(
        TurnServer server,
        IPEndPoint endpoint,
        CancellationToken cancellationToken
    )
    {
        if (server.Transport == TurnTransport.Udp)
        {
            // Connecting asks the system which of this host's addresses reaches the server.
            using var route = new Socket(
                endpoint.AddressFamily,
                SocketType.Dgram,
                ProtocolType.Udp
            );
            await route.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
            // ! A bound socket has a local end point.
            return new UdpTurnConnection(
                UdpIceSocketFactory.Bind(((IPEndPoint)route.LocalEndPoint!).Address),
                endpoint
            );
        }

        var tcp = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };
        try
        {
            await tcp.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
            Stream stream = new NetworkStream(tcp, ownsSocket: true);
            if (server.Transport == TurnTransport.Tls)
            {
                var tls = new SslStream(stream, leaveInnerStreamOpen: false);
                try
                {
                    await tls.AuthenticateAsClientAsync(
                            new SslClientAuthenticationOptions
                            {
                                TargetHost = server.Host,
                                RemoteCertificateValidationCallback = server.CertificateValidation,
                            },
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                }
                catch
                {
                    await tls.DisposeAsync().ConfigureAwait(false);
                    throw;
                }

                stream = tls;
            }

            // ! A connected socket has a local end point.
            return new StreamTurnConnection(stream, ((IPEndPoint)tcp.LocalEndPoint!).Address);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>Sends one message or frame.</summary>
    /// <param name="message">The message.</param>
    /// <param name="marking">Its DSCP and ECN codepoint; a byte stream has none of its own per message.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>A task that completes when the message is handed to the network.</returns>
    public abstract ValueTask SendAsync(
        ReadOnlyMemory<byte> message,
        IpMarking marking,
        CancellationToken cancellationToken
    );

    /// <summary>Sends one message without waiting, for the deallocation on shutdown.</summary>
    /// <param name="message">The message.</param>
    public abstract void SendFinal(ReadOnlyMemory<byte> message);

    /// <summary>Receives the next message or frame into <paramref name="buffer"/>.</summary>
    /// <param name="buffer">Where to put it.</param>
    /// <param name="cancellationToken">Cancels the receive.</param>
    /// <returns>
    /// Its length, 0 for a frame too large for the buffer, which is skipped, and the traffic class it came with.
    /// </returns>
    public abstract ValueTask<(int Length, byte TrafficClass)> ReceiveAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken
    );

    /// <inheritdoc/>
    public abstract void Dispose();

    /// <summary>
    /// A datagram each way, with its IP header fields: the server copies DSCP and ECN between the two sides
    /// (RFC 8656 section 15), so a relayed path carries them like a direct one.
    /// </summary>
    private sealed class UdpTurnConnection(IIceSocket socket, IPEndPoint server) : TurnConnection
    {
        /// <inheritdoc/>
        public override bool IsReliable => false;

        /// <inheritdoc/>
        public override IPAddress LocalAddress => socket.LocalEndPoint.Address;

        /// <inheritdoc/>
        public override ValueTask SendAsync(
            ReadOnlyMemory<byte> message,
            IpMarking marking,
            CancellationToken cancellationToken
        ) => socket.SendAsync(message, server, marking, cancellationToken);

        /// <inheritdoc/>
        public override void SendFinal(ReadOnlyMemory<byte> message)
        {
            // Not waited for: the process may be on its way out, and a datagram is handed over at once.
            _ = socket.SendAsync(message, server, default, CancellationToken.None).AsTask();
        }

        /// <inheritdoc/>
        public override async ValueTask<(int Length, byte TrafficClass)> ReceiveAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken
        )
        {
            while (true)
            {
                IceReceiveResult received = await socket
                    .ReceiveAsync(buffer, cancellationToken)
                    .ConfigureAwait(false);

                // The socket takes datagrams from anyone; the link is with the server alone.
                if (received.RemoteEndPoint.Equals(server))
                {
                    return (received.Length, received.TrafficClass);
                }
            }
        }

        /// <inheritdoc/>
        public override void Dispose() => socket.Dispose();
    }

    private sealed class StreamTurnConnection(Stream stream, IPAddress local) : TurnConnection
    {
        // RFC 8656 section 12.5's padding to a multiple of four: at most three zero bytes.
        private static readonly byte[] _padding = new byte[3];
        private readonly SemaphoreSlim _writer = new(1, 1);
        private readonly byte[] _frame = new byte[4 + 65535 + 3];

        public override bool IsReliable => true;

        public override IPAddress LocalAddress => local;

        public override async ValueTask SendAsync(
            ReadOnlyMemory<byte> message,
            IpMarking marking,
            CancellationToken cancellationToken
        )
        {
            await _writer.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await stream.WriteAsync(message, cancellationToken).ConfigureAwait(false);
                int pad = PaddingOf(message.Span);
                if (pad > 0)
                {
                    await stream
                        .WriteAsync(_padding.AsMemory(0, pad), cancellationToken)
                        .ConfigureAwait(false);
                }

                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _ = _writer.Release();
            }
        }

        public override void SendFinal(ReadOnlyMemory<byte> message)
        {
            if (!_writer.Wait(0))
            {
                return;
            }

            try
            {
                stream.Write(message.Span);
                stream.Write(_padding.AsSpan(0, PaddingOf(message.Span)));
                stream.Flush();
            }
            finally
            {
                _ = _writer.Release();
            }
        }

        public override async ValueTask<(int Length, byte TrafficClass)> ReceiveAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken
        )
        {
            await stream
                .ReadExactlyAsync(_frame.AsMemory(0, 4), cancellationToken)
                .ConfigureAwait(false);
            int length = FrameLength(_frame);
            await stream
                .ReadExactlyAsync(_frame.AsMemory(4, length - 4), cancellationToken)
                .ConfigureAwait(false);

            // The padding after a ChannelData frame is not part of it.
            int content =
                (_frame[0] & 0xC0) == 0x40
                    ? 4 + BinaryPrimitives.ReadUInt16BigEndian(_frame.AsSpan(2))
                    : length;
            if (content > buffer.Length)
            {
                return (0, 0);
            }

            _frame.AsSpan(0, content).CopyTo(buffer.Span);
            return (content, 0);
        }

        public override void Dispose()
        {
            stream.Dispose();
            _writer.Dispose();
        }

        // A STUN message is its 20-octet header and body; a ChannelData frame is its 4-octet header and
        // data, padded to four octets on a stream. Anything else means the stream lost its framing.
        private static int FrameLength(ReadOnlySpan<byte> header)
        {
            int declared = BinaryPrimitives.ReadUInt16BigEndian(header[2..]);
            return (header[0] & 0xC0) switch
            {
                0x00 => 20 + declared,
                0x40 => 4 + ((declared + 3) & ~3),
                _ => throw new IOException(
                    "The TURN stream carried a frame that is neither STUN nor ChannelData."
                ),
            };
        }

        private static int PaddingOf(ReadOnlySpan<byte> message) =>
            (message[0] & 0xC0) == 0x40 ? (4 - (message.Length & 3)) & 3 : 0;
    }
}
