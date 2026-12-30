namespace Agash.StreamTransport;

/// <summary>
/// A per-peer <see cref="ISignalingChannel"/> over a <see cref="RoomClient"/>: outbound SDP/ICE are
/// addressed to the remote peer; inbound messages are delivered by the room client routing on the
/// sender's id.
/// </summary>
internal sealed class PeerSignalingChannel(RoomClient room, PeerId peer) : ISignalingChannel
{
    private readonly SignalingInbox _inbox = new();

    public ValueTask<IDisposable> ConnectAsync(
        ISignalingReceiver receiver,
        CancellationToken cancellationToken = default
    ) => _inbox.ConnectAsync(receiver, cancellationToken);

    public Task SendDescriptionAsync(
        SessionDescription description,
        CancellationToken cancellationToken = default
    ) =>
        room.SendToAsync(
                peer,
                new SdpMessage(description.Kind, description.Sdp, To: peer),
                cancellationToken
            )
            .AsTask();

    public Task SendCandidateAsync(
        IceCandidateInit candidate,
        CancellationToken cancellationToken = default
    ) =>
        room.SendToAsync(
                peer,
                new IceMessage(
                    candidate.Candidate,
                    candidate.SdpMid,
                    candidate.SdpMLineIndex,
                    To: peer
                ),
                cancellationToken
            )
            .AsTask();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    internal ValueTask DeliverAsync(
        SessionDescription description,
        CancellationToken cancellationToken
    ) => _inbox.DeliverAsync(description, cancellationToken);

    internal ValueTask DeliverAsync(
        IceCandidateInit candidate,
        CancellationToken cancellationToken
    ) => _inbox.DeliverAsync(candidate, cancellationToken);
}
