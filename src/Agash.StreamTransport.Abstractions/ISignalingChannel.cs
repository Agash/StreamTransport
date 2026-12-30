namespace Agash.StreamTransport;

/// <summary>
/// The out-of-band channel that carries the WebRTC handshake (SDP offer/answer and ICE candidates)
/// between two peers. The transport never assumes how it is delivered - an implementation might use a
/// WebSocket, SignalR, or any other duplex channel. The host application owns reachability (for
/// example exposing a WebSocket endpoint through a tunnel); the transport only sends and receives
/// these messages.
/// </summary>
public interface ISignalingChannel : IAsyncDisposable
{
    /// <summary>Send a session description (offer or answer) to the remote peer.</summary>
    Task SendDescriptionAsync(
        SessionDescription description,
        CancellationToken cancellationToken = default
    );

    /// <summary>Send a local ICE candidate to the remote peer.</summary>
    Task SendCandidateAsync(
        IceCandidateInit candidate,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Connects the one receiver of what the remote peer sends, and hands it what arrived before it.
    /// <see cref="SignalingInbox"/> does this for an implementation.
    /// </summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="cancellationToken">Cancels handing over what arrived before.</param>
    /// <returns>The connection; disposing it disconnects the receiver.</returns>
    /// <exception cref="InvalidOperationException">Another receiver is connected.</exception>
    ValueTask<IDisposable> ConnectAsync(
        ISignalingReceiver receiver,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets a value indicating whether candidates travel on their own as they are gathered (trickle ICE). A channel that carries
    /// one description each way and nothing else (WHIP, WHEP) says false, and a session then sends its
    /// description once every candidate is in it.
    /// </summary>
    bool SupportsTrickle => true;
}
