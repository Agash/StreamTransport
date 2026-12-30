namespace Agash.StreamTransport.Media;

/// <summary>An open audio input over any <see cref="IAudioSource"/>.</summary>
/// <param name="source">The source.</param>
/// <param name="info">What was opened.</param>
/// <param name="owner">What disposing the input releases: usually the source itself.</param>
public sealed class AudioInput(IAudioSource source, AudioInputInfo info, IDisposable? owner = null)
    : IAudioInput
{
    private int _disposed;

    /// <inheritdoc/>
    public AudioInputInfo Info { get; } = info ?? throw new ArgumentNullException(nameof(info));

    /// <inheritdoc/>
    public AudioFormat Format => source.Format;

    /// <inheritdoc/>
    public IDisposable Connect(IAudioFrameConsumer consumer) => source.Connect(consumer);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            (owner ?? source as IDisposable)?.Dispose();
        }
    }
}
