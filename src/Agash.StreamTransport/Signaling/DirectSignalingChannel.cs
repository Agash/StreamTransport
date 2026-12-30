namespace Agash.StreamTransport;

/// <summary>
/// An <see cref="ISignalingChannel"/> between two peers that share one link and need no room: everything that
/// arrives is from the other peer. It runs over any <see cref="IDuplexSignalingTransport"/>, such as a WebSocket one
/// peer accepts from the other. The caller owns the link.
/// </summary>
/// <param name="link">The link to the other peer.</param>
public sealed class DirectSignalingChannel(IDuplexSignalingTransport link) : ISignalingChannel
{
    private readonly SignalingInbox _inbox = new();

    /// <inheritdoc/>
    public ValueTask<IDisposable> ConnectAsync(
        ISignalingReceiver receiver,
        CancellationToken cancellationToken = default
    ) => _inbox.ConnectAsync(receiver, cancellationToken);

    /// <inheritdoc/>
    public Task SendDescriptionAsync(
        SessionDescription description,
        CancellationToken cancellationToken = default
    )
    {
        return link.SendAsync(new SdpMessage(description.Kind, description.Sdp), cancellationToken)
            .AsTask();
    }

    /// <inheritdoc/>
    public Task SendCandidateAsync(
        IceCandidateInit candidate,
        CancellationToken cancellationToken = default
    )
    {
        return link.SendAsync(
                new IceMessage(candidate.Candidate, candidate.SdpMid, candidate.SdpMLineIndex),
                cancellationToken
            )
            .AsTask();
    }

    /// <summary>Delivers what the other peer sends until the link closes.</summary>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>A task that completes when the link closed.</returns>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        await foreach (
            SignalingMessage message in link.ReceiveAsync(cancellationToken).ConfigureAwait(false)
        )
        {
            switch (message)
            {
                case SdpMessage sdp:
                    await _inbox
                        .DeliverAsync(new SessionDescription(sdp.Kind, sdp.Sdp), cancellationToken)
                        .ConfigureAwait(false);
                    break;
                case IceMessage ice:
                    await _inbox
                        .DeliverAsync(
                            new IceCandidateInit(ice.Candidate, ice.SdpMid, ice.SdpMLineIndex),
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                    break;
                default:
                    // The other messages are a room's.
                    break;
            }
        }
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
