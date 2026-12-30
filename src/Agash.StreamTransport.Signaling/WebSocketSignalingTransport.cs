using System.Buffers;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport;

/// <summary>
/// Carries <see cref="SignalingMessage"/>s over a duplex WebSocket, in the canonical
/// <see cref="SignalingJson"/> format. Symmetric: the relay wraps a server-accepted socket and the
/// room-aware client wraps a <see cref="ClientWebSocket"/>. Implements
/// <see cref="IDuplexSignalingTransport"/>: send via <see cref="SendAsync"/>, read via
/// <see cref="ReceiveAsync"/>. Set <paramref name="ownsSocket"/> so
/// disposing the transport closes and disposes the socket (the client owns its socket; the relay handler
/// keeps ownership of the request socket).
/// </summary>
/// <param name="socket">The connected socket.</param>
/// <param name="ownsSocket">Whether disposing the transport closes and disposes the socket.</param>
/// <param name="logger">The logging; none when null.</param>
/// <param name="timeProvider">The clock the close timeout runs on; the system's when null.</param>
public sealed partial class WebSocketSignalingTransport(
    WebSocket socket,
    bool ownsSocket = false,
    ILogger<WebSocketSignalingTransport>? logger = null,
    TimeProvider? timeProvider = null
) : IDuplexSignalingTransport
{
    // Far above any session description; a peer that sends more is closed, so none can fill the memory.
    private const int MaximumMessageBytes = 1024 * 1024;
    private const int ReceiveBytes = 16 * 1024;

    private static readonly TimeSpan _closeTimeout = TimeSpan.FromSeconds(2);
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    private readonly ILogger _logger = logger ?? NullLogger<WebSocketSignalingTransport>.Instance;

    private readonly SemaphoreSlim _sendLock = new(1, 1);

    /// <inheritdoc/>
    public async ValueTask SendAsync(
        SignalingMessage message,
        CancellationToken cancellationToken = default
    )
    {
        byte[] bytes = SignalingJson.SerializeToUtf8Bytes(message);
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await socket
                .SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<SignalingMessage> ReceiveAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        var message = new ArrayBufferWriter<byte>(ReceiveBytes);
        while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            message.ResetWrittenCount();
            ValueWebSocketReceiveResult result;
            do
            {
                try
                {
                    result = await socket
                        .ReceiveAsync(message.GetMemory(ReceiveBytes), cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (WebSocketException exception)
                {
                    LogConnectionLost(exception, exception.WebSocketErrorCode);
                    yield break;
                }

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    LogClosedByPeer(socket.CloseStatus, socket.CloseStatusDescription);
                    await CloseOutputAsync(WebSocketCloseStatus.NormalClosure)
                        .ConfigureAwait(false);
                    yield break;
                }

                message.Advance(result.Count);
                if (message.WrittenCount > MaximumMessageBytes)
                {
                    LogMessageTooBig(MaximumMessageBytes);
                    await CloseOutputAsync(WebSocketCloseStatus.MessageTooBig)
                        .ConfigureAwait(false);
                    yield break;
                }
            } while (!result.EndOfMessage);

            SignalingMessage? parsed;
            try
            {
                parsed = SignalingJson.Deserialize(message.WrittenSpan);
            }
            catch (System.Text.Json.JsonException exception)
            {
                // A malformed frame is dropped and the connection kept.
                LogMalformedFrame(exception, message.WrittenCount);
                continue;
            }

            if (parsed is not null)
            {
                yield return parsed;
            }
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (ownsSocket)
        {
            // A peer that never answers the close frame must not hold disposal: give the handshake a
            // moment, then drop the connection.
            using var timeout = new CancellationTokenSource(_closeTimeout, _time);
            try
            {
                if (socket.State == WebSocketState.Open)
                {
                    await socket
                        .CloseAsync(
                            WebSocketCloseStatus.NormalClosure,
                            statusDescription: null,
                            timeout.Token
                        )
                        .ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
            {
                // Deliberately not logged: the connection is being torn down either way, and an
                // unanswered or failed close changes nothing for the caller.
                socket.Abort();
            }

            socket.Dispose();
        }

        _sendLock.Dispose();
    }

    // Sends the close frame: the reply to a peer's, without which its CloseAsync waits for a frame that never
    // comes, or the reason this side stops reading.
    private async Task CloseOutputAsync(WebSocketCloseStatus status)
    {
        if (socket.State is not (WebSocketState.CloseReceived or WebSocketState.Open))
        {
            return;
        }

        using var timeout = new CancellationTokenSource(_closeTimeout, _time);
        try
        {
            await socket
                .CloseOutputAsync(status, statusDescription: null, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // Deliberately not logged: nothing more is read either way; without the frame the peer's
            // close handshake ends by its own timeout.
        }
    }

    [LoggerMessage(
        EventId = 2823,
        Level = LogLevel.Warning,
        Message = "A signaling message over {Maximum} bytes ended the connection."
    )]
    private partial void LogMessageTooBig(int maximum);

    [LoggerMessage(
        EventId = 2820,
        Level = LogLevel.Information,
        Message = "The signaling connection was lost ({ErrorCode})."
    )]
    private partial void LogConnectionLost(Exception exception, WebSocketError errorCode);

    [LoggerMessage(
        EventId = 2821,
        Level = LogLevel.Debug,
        Message = "The peer closed the signaling connection ({Status}: {Description})."
    )]
    private partial void LogClosedByPeer(WebSocketCloseStatus? status, string? description);

    [LoggerMessage(
        EventId = 2822,
        Level = LogLevel.Warning,
        Message = "Dropped a signaling frame of {Bytes} bytes that is not a signaling message."
    )]
    private partial void LogMalformedFrame(Exception exception, long bytes);
}
