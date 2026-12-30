using System.Diagnostics.CodeAnalysis;

namespace Agash.StreamTransport.Media;

/// <summary>The consumers connected to an <see cref="IAudioSource"/>.</summary>
/// <param name="run">
/// Starts the source when it is told that consumers are connected, and stops it when none are. What it throws when a
/// consumer connects goes to that caller, and the consumer is not connected.
/// </param>
/// <param name="failed">Called with what a consumer threw at a frame, and with what stopping threw.</param>
/// <param name="close">Called once at the end, after the source was stopped for good.</param>
public sealed class AudioConsumers(Action<bool> run, Action<Exception> failed, Action? close = null)
    : FrameConsumers<IAudioFrameConsumer, AudioConsumers.Anything>(
        wanted => run(!wanted.IsEmpty),
        failed,
        close
    ),
        IAudioFrameConsumer
{
    /// <summary>Connects a consumer.</summary>
    /// <param name="consumer">Where frames go.</param>
    /// <returns>A handle that stops delivery when disposed.</returns>
    public IDisposable Connect(IAudioFrameConsumer consumer) => Connect(consumer, default);

    /// <summary>Hands a frame to every consumer.</summary>
    /// <param name="frame">The frame.</param>
    public void OnFrame(in AudioFrame frame) =>
        Deliver(in frame, static (in f, consumer, _) => consumer.OnFrame(in f));

    /// <summary>Audio consumers take a source's one format.</summary>
    [SuppressMessage(
        "Design",
        "CA1034",
        Justification = "Stands for the constraints audio consumers have none of; it is only this type's type argument."
    )]
    public readonly record struct Anything;
}
