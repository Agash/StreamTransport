using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Threading;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.TestSignal;

/// <summary>
/// The test signal's video: a frame a period on the generator's clock while a consumer is connected, captured as it is
/// made, as a camera stamps a frame when it takes it. Stamped with a schedule instead, a frame would leave up to a
/// period after its own capture time.
/// </summary>
internal sealed partial class TestSignalVideoInput : IVideoInput
{
    private readonly TestSignalGenerator _generator;
    private readonly VideoInputMode _mode;
    private readonly bool _grain;
    private readonly ILogger _logger;
    private readonly VideoConsumers _consumers;

    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "The thread it paces disposes it as it ends."
    )]
    private Pace? _pace;

    /// <summary>Initializes a new instance of the <see cref="TestSignalVideoInput"/> class: an input.</summary>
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
            _pace?.Stop();
            _pace = null;
        }
        else if (_pace is null)
        {
            Pace pace = new(_generator.Clock, Period);
            _pace = pace;
            new Thread(() => Push(pace)) { IsBackground = true, Name = "Test signal" }.Start();
        }
    }

    private TimeSpan Period => TimeSpan.FromSeconds(1 / (_mode.FrameRate ?? 30));

    private void Push(Pace pace)
    {
        VideoSize size = _mode.Size;
        TimeSpan period = Period;
        byte[] nv12 = new byte[size.Width * size.Height * 3 / 2];
        byte[] bgra =
            _mode.PixelFormat == PixelFormat.Bgra ? new byte[size.Width * size.Height * 4] : [];
        MediaTime previous = _generator.Clock.Now;
        using (pace)
        {
            while (pace.WaitForNext())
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
    }

    [LoggerMessage(2910, LogLevel.Warning, "A consumer failed to take a test signal frame.")]
    private partial void LogConsumerFailed(Exception exception);

    // When each frame is due, counted from the first: a timer with whole milliseconds would send 62.5 frames a second
    // for 60. Frames whose time passed while one was made are left out, as a camera leaves them out.
    private sealed class Pace : IDisposable
    {
        private readonly Lock _gate = new();
        private readonly MediaClock _clock;
        private readonly TimeSpan _period;
        private readonly MediaTime _start;
        private readonly DeadlineSignal _wake;
        private long _frame;
        private volatile bool _stopped;

        public Pace(MediaClock clock, TimeSpan period)
        {
            _clock = clock;
            _period = period;
            _start = clock.Now;
            _wake = new DeadlineSignal(clock.TimeProvider, Now);

            // Read on every call: a method group on the value would keep the first one.
            TimeSpan Now() => clock.Now.ToTimeSpan();
        }

        // Called with the consumers' lock held, by a consumer inside its own frame too, so it does not wait.
        public void Stop()
        {
            // The thread leaves as soon as it sees the flag, and lets go of the signal it is woken with.
            lock (_gate)
            {
                _stopped = true;
                _wake.Signal();
            }
        }

        public bool WaitForNext()
        {
            _frame = Math.Max(_frame + 1, (long)((_clock.Now - _start) / _period) + 1);
            MediaTime due = _start + (_period * _frame);
            while (!_stopped && _clock.Now < due)
            {
                _wake.WaitUntil(due.ToTimeSpan());
            }

            return !_stopped;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _wake.Dispose();
            }
        }
    }
}
