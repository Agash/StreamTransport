namespace Agash.StreamTransport.Media;

/// <summary>An audio output over any <see cref="IAudioSink"/>.</summary>
/// <param name="sink">The sink.</param>
/// <param name="provider">The provider that made it.</param>
/// <param name="name">The device or name it plays to.</param>
/// <param name="owner">What disposing the output releases: usually the sink itself.</param>
public sealed class AudioOutput(
    IAudioSink sink,
    string provider,
    string name,
    IDisposable? owner = null
) : IAudioOutput
{
    private int _disposed;

    /// <inheritdoc/>
    public string Provider { get; } = provider;

    /// <inheritdoc/>
    public string Name { get; } = name;

    /// <inheritdoc/>
    public TimeSpan? OutputLatency => sink.OutputLatency;

    /// <inheritdoc/>
    public AudioConstraints Constraints => sink.Constraints;

    /// <inheritdoc/>
    public void OnFrame(in AudioFrame frame) => sink.OnFrame(in frame);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            (owner ?? sink as IDisposable)?.Dispose();
        }
    }
}
