using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>The consumers connected to an <see cref="IVideoSource"/>.</summary>
/// <param name="run">
/// Brings the source in line with what the connected consumers accept: starts it, changes it, or stops it when there
/// are none. What it throws when a consumer connects goes to that caller, and the consumer is not connected.
/// </param>
/// <param name="failed">Called with what a consumer threw at a frame, and with what stopping threw.</param>
/// <param name="close">Called once at the end, after the source was stopped for good.</param>
public sealed class VideoConsumers(
    Action<ImmutableArray<VideoConstraints>> run,
    Action<Exception> failed,
    Action? close = null
) : FrameConsumers<IVideoFrameConsumer, VideoConstraints>(run, failed, close)
{
    /// <summary>A call of one consumer with a frame made for it.</summary>
    /// <typeparam name="TState">The type of what the call makes the frame of.</typeparam>
    /// <param name="state">What the call makes the frame of.</param>
    /// <param name="consumer">The consumer.</param>
    /// <param name="constraints">What it accepts.</param>
    public delegate void Renderer<TState>(
        in TState state,
        IVideoFrameConsumer consumer,
        VideoConstraints constraints
    )
        where TState : allows ref struct;

    /// <summary>Connects a consumer.</summary>
    /// <param name="consumer">Where frames go.</param>
    /// <param name="constraints">What the consumer accepts.</param>
    /// <returns>A handle that stops delivery when disposed.</returns>
    public new IDisposable Connect(IVideoFrameConsumer consumer, VideoConstraints constraints)
    {
        ArgumentNullException.ThrowIfNull(constraints);
        return base.Connect(consumer, constraints);
    }

    /// <summary>Hands a frame to every consumer.</summary>
    /// <param name="frame">The frame.</param>
    public void Deliver(in VideoFrame frame) =>
        base.Deliver(in frame, static (in f, consumer, _) => consumer.OnFrame(in f));

    /// <summary>Calls each consumer with a frame made for what it accepts.</summary>
    /// <typeparam name="TState">The type of what the call makes the frame of.</typeparam>
    /// <param name="state">What the call makes the frame of.</param>
    /// <param name="render">The call.</param>
    public void Deliver<TState>(in TState state, Renderer<TState> render)
        where TState : allows ref struct
    {
        ArgumentNullException.ThrowIfNull(render);
        base.Deliver(in state, render.Invoke);
    }
}
