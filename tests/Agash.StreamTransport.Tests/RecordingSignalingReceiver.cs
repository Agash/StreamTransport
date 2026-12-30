namespace Agash.StreamTransport.Tests;

/// <summary>Keeps what a signaling channel delivers, in order.</summary>
internal sealed class RecordingSignalingReceiver : ISignalingReceiver
{
    public List<object> Received { get; } = [];

    public IEnumerable<SessionDescription> Descriptions => Received.OfType<SessionDescription>();

    public ValueTask OnDescriptionAsync(
        SessionDescription description,
        CancellationToken cancellationToken = default
    )
    {
        Received.Add(description);
        return ValueTask.CompletedTask;
    }

    public ValueTask OnCandidateAsync(
        IceCandidateInit candidate,
        CancellationToken cancellationToken = default
    )
    {
        Received.Add(candidate);
        return ValueTask.CompletedTask;
    }
}
