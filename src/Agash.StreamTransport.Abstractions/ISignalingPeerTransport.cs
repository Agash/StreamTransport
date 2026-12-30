using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>
/// One peer's outbound link as seen by the router: the router calls this to push a message down to that
/// peer's transport (a WebSocket frame, a SignalR client call, etc.). Implemented by the host transport
/// adapter, not by the transport library.
/// </summary>
public interface ISignalingPeerTransport
{
    /// <summary>Send a message to this peer.</summary>
    ValueTask SendAsync(SignalingMessage message, CancellationToken cancellationToken = default);
}
