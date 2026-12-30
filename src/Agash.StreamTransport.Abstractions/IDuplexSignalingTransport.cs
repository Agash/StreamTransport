namespace Agash.StreamTransport;

/// <summary>
/// A full-duplex signaling link to a router, from the client's side: send messages out and read the messages
/// that come in until it closes. The room-aware client (<c>RoomClient</c>) is built on this, so the link can
/// be a plain WebSocket, a SignalR connection, or anything else a host already has - a host can, for
/// example, implement this over an existing SignalR hub instead of opening a separate WebSocket.
/// </summary>
public interface IDuplexSignalingTransport : ISignalingPeerTransport, IAsyncDisposable
{
    /// <summary>Reads the inbound messages, for one reader at a time.</summary>
    /// <param name="cancellationToken">Stops reading.</param>
    /// <returns>The messages in order; the sequence ends when the link closes.</returns>
    IAsyncEnumerable<SignalingMessage> ReceiveAsync(CancellationToken cancellationToken = default);
}
