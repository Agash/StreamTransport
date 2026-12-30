namespace Agash.StreamTransport.Media;

/// <summary>A video output over any <see cref="IVideoSink"/>.</summary>
/// <param name="sink">The sink.</param>
/// <param name="provider">The provider that made it.</param>
/// <param name="name">The name it is published under.</param>
/// <param name="owner">What disposing the output releases: usually the sink itself.</param>
public sealed class VideoOutput(
    IVideoSink sink,
    string provider,
    string name,
    IDisposable? owner = null
) : IVideoOutput
{
    private int _disposed;

    /// <inheritdoc/>
    public string Provider { get; } = provider;

    /// <inheritdoc/>
    public string Name { get; } = name;

    /// <inheritdoc/>
    public TimeSpan? OutputLatency => sink.OutputLatency;

    /// <inheritdoc/>
    public VideoConstraints Constraints => sink.Constraints;

    /// <inheritdoc/>
    public void OnFrame(in VideoFrame frame) => sink.OnFrame(in frame);

    /// <inheritdoc/>
    public VideoRenderResult Render<TState>(
        VideoFormat format,
        scoped in TState state,
        VideoTargetRenderer<TState> render
    )
        where TState : allows ref struct => sink.Render(format, in state, render);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            (owner ?? sink as IDisposable)?.Dispose();
        }
    }
}
