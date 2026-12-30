using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.TestSignal;

/// <summary>
/// The test signal's audio: 10 ms of 48 kHz stereo float at a time while a consumer is connected, sample-exact against
/// the generator's origin.
/// </summary>
internal sealed partial class TestSignalAudioInput : IAudioInput
{
    private const int SampleRate = 48_000;
    private const int Channels = 2;
    private const int FrameSamples = SampleRate / 100;

    private readonly TestSignalGenerator _generator;
    private readonly ILogger _logger;
    private readonly AudioConsumers _consumers;

    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "Disposing the consumers disconnects them, which disposes it."
    )]
    private CancellationTokenSource? _stop;

    /// <summary>Initializes a new instance of the <see cref="TestSignalAudioInput"/> class: an input.</summary>
    /// <param name="generator">The signal.</param>
    /// <param name="info">What was opened.</param>
    /// <param name="loggers">Where it logs.</param>
    public TestSignalAudioInput(
        TestSignalGenerator generator,
        AudioInputInfo info,
        ILoggerFactory loggers
    )
    {
        _generator = generator;
        _logger = loggers.CreateLogger<TestSignalAudioInput>();
        _consumers = new AudioConsumers(Run, LogConsumerFailed);
        Info = info;
    }

    /// <inheritdoc/>
    public AudioInputInfo Info { get; }

    /// <inheritdoc/>
    public AudioFormat Format { get; } = new(SampleFormat.F32, SampleRate, Channels);

    /// <inheritdoc/>
    public IDisposable Connect(IAudioFrameConsumer consumer) => _consumers.Connect(consumer);

    /// <inheritdoc/>
    public void Dispose() => _consumers.Dispose();

    private void Run(bool connected)
    {
        if (!connected)
        {
            _stop?.Cancel();
            _stop?.Dispose();
            _stop = null;
        }
        else if (_stop is null)
        {
            _stop = new CancellationTokenSource();
            _ = PushAsync(_stop.Token);
        }
    }

    private async Task PushAsync(CancellationToken cancellationToken)
    {
        float[] samples = new float[FrameSamples * Channels];
        ClockRate rate = new(SampleRate);
        using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(10), _generator.TimeProvider);
        long next =
            rate.ToTicks(_generator.Clock.Now - _generator.Origin) / FrameSamples * FrameSamples;
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                long due = rate.ToTicks(_generator.Clock.Now - _generator.Origin);
                while (next + FrameSamples <= due)
                {
                    TestSignalGenerator.Fill(samples, Channels, SampleRate, next);
                    AudioFrame frame = new(
                        samples,
                        SampleRate,
                        Channels,
                        MediaTimestamp.Captured(_generator.Origin + rate.ToTimeSpan(next))
                    );
                    next += FrameSamples;
                    _consumers.OnFrame(in frame);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Deliberately not logged: cancellation is how the signal stops.
        }
    }

    [LoggerMessage(2911, LogLevel.Warning, "A consumer failed to take test signal audio.")]
    private partial void LogConsumerFailed(Exception exception);
}
