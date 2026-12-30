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
        byte[] buffer = new byte[64 * 1024];
        while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            await using var message = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                try
                {
                    result = await socket
                        .ReceiveAsync(buffer, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (WebSocketException exception)
                {
                    LogConnectionLost(exception, exception.WebSocketErrorCode);
                    yield break;
                }

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    LogClosedByPeer(result.CloseStatus, result.CloseStatusDescription);
                    await AnswerCloseAsync().ConfigureAwait(false);
                    yield break;
                }

                message.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            SignalingMessage? parsed;
            try
            {
                parsed = SignalingJson.Deserialize(
                    message.GetBuffer().AsSpan(0, (int)message.Length)
                );
            }
            catch (System.Text.Json.JsonException exception)
            {
                // A malformed frame is dropped and the connection kept.
                LogMalformedFrame(exception, message.Length);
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

    // Completes a close the peer started. Without the reply the peer's CloseAsync waits for a frame
    // that never comes.
    private async Task AnswerCloseAsync()
    {
        if (socket.State != WebSocketState.CloseReceived)
        {
            return;
        }

        using var timeout = new CancellationTokenSource(_closeTimeout, _time);
        try
        {
            await socket
                .CloseOutputAsync(
                    WebSocketCloseStatus.NormalClosure,
                    statusDescription: null,
                    timeout.Token
                )
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // Deliberately not logged: the peer has already closed; failing to acknowledge it only
            // means its close handshake ends by its own timeout.
        }
    }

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
