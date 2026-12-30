namespace Agash.StreamTransport.Media;

/// <summary>
/// An open video input over any <see cref="IVideoSource"/>: what a provider returns when its source type
/// does not implement <see cref="IVideoInput"/> itself.
/// </summary>
/// <param name="source">The source.</param>
/// <param name="info">What was opened.</param>
/// <param name="mode">The mode it captures in; null when it delivers whatever its producer sends.</param>
/// <param name="owner">What disposing the input releases: usually the source itself.</param>
public sealed class VideoInput(
    IVideoSource source,
    VideoInputInfo info,
    VideoInputMode? mode = null,
    IDisposable? owner = null
) : IVideoInput
{
    private int _disposed;

    /// <inheritdoc/>
    public VideoInputInfo Info { get; } = info ?? throw new ArgumentNullException(nameof(info));

    /// <inheritdoc/>
    public VideoInputMode? Mode { get; } = mode;

    /// <inheritdoc/>
    public IDisposable Connect(IVideoFrameConsumer consumer, VideoConstraints constraints) =>
        source.Connect(consumer, constraints);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            (owner ?? source as IDisposable)?.Dispose();
        }
    }
}
