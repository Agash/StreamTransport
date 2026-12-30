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

    /// <summary>Raised when a session description arrives from the remote peer.</summary>
    event Func<SessionDescription, Task>? DescriptionReceived;

    /// <summary>Raised when an ICE candidate arrives from the remote peer.</summary>
    event Func<IceCandidateInit, Task>? IceCandidateReceived;

    /// <summary>
    /// Whether candidates travel on their own as they are gathered (trickle ICE). A channel that carries
    /// one description each way and nothing else (WHIP, WHEP) says false, and a session then sends its
    /// description once every candidate is in it.
    /// </summary>
    bool SupportsTrickle => true;
}
