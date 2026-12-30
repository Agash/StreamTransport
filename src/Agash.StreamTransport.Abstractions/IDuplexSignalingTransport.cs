using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>
/// A full-duplex signaling link to a router, from the client's side: send messages out, receive messages
/// in, and pump until closed. The room-aware client (<c>RoomClient</c>) is built on this, so the link can
/// be a plain WebSocket, a SignalR connection, or anything else a host already has - a host can, for
/// example, implement this over an existing SignalR hub instead of opening a separate WebSocket.
/// </summary>
public interface IDuplexSignalingTransport : ISignalingPeerTransport, IAsyncDisposable
{
    /// <summary>Raised for each inbound signaling message from the router.</summary>
    event Func<SignalingMessage, Task>? MessageReceived;

    /// <summary>Pump inbound messages until the link closes or the token is cancelled.</summary>
    Task RunAsync(CancellationToken cancellationToken = default);
}
