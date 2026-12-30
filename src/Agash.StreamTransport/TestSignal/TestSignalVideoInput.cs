using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.TestSignal;

/// <summary>
/// The test signal's video: a frame a tick on the generator's clock while a consumer is connected, captured as it is
/// made, as a camera stamps a frame when it takes it. Stamped with a schedule instead, a frame would leave up to a
/// period after its own capture time, and a late tick would send the frames it missed in a burst.
/// </summary>
internal sealed partial class TestSignalVideoInput : IVideoInput
{
    private readonly TestSignalGenerator _generator;
    private readonly VideoInputMode _mode;
    private readonly bool _grain;
    private readonly ILogger _logger;
    private readonly VideoConsumers _consumers;
    private CancellationTokenSource? _stop;

    /// <summary>An input.</summary>
    /// <param name="generator">The signal.</param>
    /// <param name="info">What was opened.</param>
    /// <param name="mode">The size, format and rate.</param>
    /// <param name="grain">Whether the picture has grain.</param>
    /// <param name="loggers">Where it logs.</param>
    public TestSignalVideoInput(
        TestSignalGenerator generator,
        VideoInputInfo info,
        VideoInputMode mode,
        bool grain,
        ILoggerFactory loggers
    )
    {
        _generator = generator;
        _mode = mode;
        _grain = grain;
        _logger = loggers.CreateLogger<TestSignalVideoInput>();
        _consumers = new VideoConsumers(Run, LogConsumerFailed);
        Info = info;
    }

    /// <inheritdoc/>
    public VideoInputInfo Info { get; }

    /// <inheritdoc/>
    public VideoInputMode? Mode => _mode;

    /// <inheritdoc/>
    public IDisposable Connect(IVideoFrameConsumer consumer, VideoConstraints constraints) =>
        _consumers.Connect(consumer, constraints);

    /// <inheritdoc/>
    public void Dispose() => _consumers.Dispose();

    private void Run(ImmutableArray<VideoConstraints> connected)
    {
        if (connected.IsEmpty)
        {
            _stop?.Cancel();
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
        VideoSize size = _mode.Size;
        var period = TimeSpan.FromSeconds(1 / (_mode.FrameRate ?? 30));
        byte[] nv12 = new byte[size.Width * size.Height * 3 / 2];
        byte[] bgra =
            _mode.PixelFormat == PixelFormat.Bgra ? new byte[size.Width * size.Height * 4] : [];
        MediaTime previous = _generator.Clock.Now;
        using PeriodicTimer timer = new(period, _generator.TimeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                MediaTime time = _generator.Clock.Now;
                bool flash = _generator.IsFlash(previous, time, period);
                previous = time;
                if (bgra.Length > 0)
                {
                    _generator.DrawBgra(bgra, size.Width * 4, nv12, size, time, flash, _grain);
                }
                else
                {
                    Span<byte> luma = nv12.AsSpan(0, size.Width * size.Height);
                    _generator.Draw(luma, nv12.AsSpan(luma.Length), size, time, flash, _grain);
                }

                VideoFrame frame = new(
                    new CpuImage(PlaneLayout.Packed(_mode.PixelFormat, size)),
                    new VideoFormat(_mode.PixelFormat, size.Width, size.Height),
                    MediaTimestamp.Captured(time),
                    bgra.Length > 0 ? bgra : nv12,
                    color: bgra.Length > 0 ? VideoColor.Srgb : VideoColor.Bt709,
                    duration: period
                );
                _consumers.Deliver(in frame);
            }
        }
        catch (OperationCanceledException)
        {
            // Deliberately not logged: cancellation is how the signal stops.
        }
    }

    [LoggerMessage(2910, LogLevel.Warning, "A consumer failed to take a test signal frame.")]
    private partial void LogConsumerFailed(Exception exception);
}
