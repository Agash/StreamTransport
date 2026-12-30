namespace Agash.StreamTransport.Signaling;

/// <summary>One connected peer in a room: its id, role, and the link the router pushes messages down.</summary>
/// <remarks>
/// Other peers reach it from the moment it is in the room, but nothing goes down its link before its welcome.
/// </remarks>
internal sealed class Peer(PeerId id, PeerRole role, ISignalingPeerTransport transport)
{
    private readonly TaskCompletionSource _welcomed = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    public PeerId Id => id;

    public PeerInfo Info => new(id, role);

    /// <summary>Sends the welcome and lets the other peers' messages through after it.</summary>
    public async ValueTask WelcomeAsync(WelcomeMessage welcome, CancellationToken cancellationToken)
    {
        try
        {
            await transport.SendAsync(welcome, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // A link that failed its welcome fails what follows too, so nobody waits for it.
            _welcomed.TrySetResult();
        }
    }

    public async ValueTask SendAsync(SignalingMessage message, CancellationToken cancellationToken)
    {
        await _welcomed.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        await transport.SendAsync(message, cancellationToken).ConfigureAwait(false);
    }
}
