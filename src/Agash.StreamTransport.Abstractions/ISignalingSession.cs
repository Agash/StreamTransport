using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>
/// A live signaling session for one connected peer. The host transport adapter creates it via
/// <see cref="ISignalingRouter.Connect"/>, feeds inbound messages through <see cref="ReceiveAsync"/>,
/// and disposes it when the underlying connection closes.
/// </summary>
public interface ISignalingSession : IAsyncDisposable
{
    /// <summary>The peer's id once it has completed the hello handshake, or null before then.</summary>
    PeerId? PeerId { get; }

    /// <summary>Hand an inbound message from this peer's transport to the router for processing/routing.</summary>
    ValueTask ReceiveAsync(SignalingMessage message, CancellationToken cancellationToken = default);
}
