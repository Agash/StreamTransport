namespace Agash.StreamTransport;

/// <summary>
/// Takes what the remote peer sends over an <see cref="ISignalingChannel"/>. The channel waits for each call before
/// the next one, and what a call throws reaches whoever delivered the message.
/// </summary>
public interface ISignalingReceiver
{
    /// <summary>Takes a session description from the remote peer.</summary>
    /// <param name="description">The offer or answer.</param>
    /// <param name="cancellationToken">Cancels handling it.</param>
    /// <returns>A task that completes when the description is applied and, for an offer, answered.</returns>
    ValueTask OnDescriptionAsync(
        SessionDescription description,
        CancellationToken cancellationToken = default
    );

    /// <summary>Takes an ICE candidate from the remote peer.</summary>
    /// <param name="candidate">The candidate; an empty one ends the peer's candidates.</param>
    /// <param name="cancellationToken">Cancels handling it.</param>
    /// <returns>A task that completes when the candidate is added.</returns>
    ValueTask OnCandidateAsync(
        IceCandidateInit candidate,
        CancellationToken cancellationToken = default
    );
}
