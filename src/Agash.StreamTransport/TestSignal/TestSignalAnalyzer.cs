using System.Buffers;
using System.Numerics.Tensors;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.TestSignal;

/// <summary>
/// Measures a received test signal where it leaves the session: wrap the video and audio outputs with it
/// and it notes when each flash and each click is handed on, pairs them, and reads every frame's
/// barcode against this machine's wall clock. The wrapped outputs still get every frame.
/// </summary>
/// <remarks>
/// It reads CPU frames in NV12, I420 or BGRA; give it an output that takes those (or none) to measure. The
/// times are when the session releases media to the outputs, so a device's own output buffering is not
/// part of the offset.
/// </remarks>
public sealed partial class TestSignalAnalyzer
{
    /// <summary>
    /// The largest latency a barcode is believed for; one further from the receiver's clock is counted as
    /// unreadable rather than averaged in.
    /// </summary>
    public static readonly TimeSpan MaxLatency = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a stream counts as starting after its first frame, while encoders and decoders open: its largest
    /// latency after that is reported apart.
    /// </summary>
    public static readonly TimeSpan StartUp = TimeSpan.FromSeconds(5);

    private static readonly VideoConstraints _analyzedVideo = VideoConstraints.Cpu(
        PixelFormat.Nv12,
        PixelFormat.I420
    );

    private static readonly VideoConstraints _analyzedAlpha = VideoConstraints.Cpu(
        PixelFormat.Bgra
    );

    private static readonly AudioConstraints _analyzedAudio = new([48_000], [SampleFormat.F32], 2);

    private readonly TimeProvider _time;
    private readonly MediaClock _clock;
    private readonly Lock _gate = new();
    private readonly List<MediaTime> _flashes = [];
    private readonly List<MediaTime> _clicks = [];
    private readonly ILogger _logger;

    // Latency as running totals: a session measured for hours keeps no list of every frame.
    private int _latencyCount;
    private long _latencyTicks;
    private TimeSpan _latencyMin = TimeSpan.MaxValue;
    private TimeSpan _latencyMax = TimeSpan.MinValue;
    private DateTimeOffset? _latencyMaxAt;
    private DateTimeOffset? _firstFrameAt;
    private TimeSpan _settledMax;
    private DateTimeOffset? _settledMaxAt;
    private bool _flashing;
    private bool _clicking;

    // Silent before the first sample, so a click right at the start counts; far from the end of its range.
    private long _silentSamples = int.MaxValue;
    private int _unreadable;
    private int _withAlpha;

    /// <summary>Initializes a new instance of the <see cref="TestSignalAnalyzer"/> class: an analyzer on a clock.</summary>
    /// <param name="timeProvider">The clock; the system's when null.</param>
    /// <param name="logger">Where frames it cannot measure are reported.</param>
    public TestSignalAnalyzer(
        TimeProvider? timeProvider = null,
        ILogger<TestSignalAnalyzer>? logger = null
    )
    {
        _time = timeProvider ?? TimeProvider.System;
        _clock = new MediaClock(_time);
        _logger = logger ?? NullLogger<TestSignalAnalyzer>.Instance;
    }

    /// <summary>
    /// Gets or sets the level, in [0, 1], audio must reach to count as a click; 0.1 by default, which a click at the
    /// generator's level reaches through any output. A recording made at a lower volume needs it lower.
    /// </summary>
    public float ClickThreshold
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1f);
            field = value;
        }
    } = 0.1f;

    /// <summary>
    /// Gets or initializes a value indicating whether the video's alpha is measured too, for a signal sent as BGRA: the analyzer then asks for BGRA,
    /// so a session unpacks the alpha for it.
    /// </summary>
    public bool MeasuresAlpha { get; init; }

    private VideoConstraints Analyzed => MeasuresAlpha ? _analyzedAlpha : _analyzedVideo;

    /// <summary>A video output that measures, then hands frames to <paramref name="inner"/>.</summary>
    /// <remarks>
    /// In front of an output it takes what the output takes. Pictures in memory in NV12 or I420 are
    /// measured as they pass. GPU frames are read back into memory to be measured when a
    /// <paramref name="registry"/> is given, which then also hands frames to the output rather than
    /// letting a processor draw into the output's surface (one GPU copy, while measuring); without one
    /// they pass unmeasured. Disposing the output releases the read-back.
    /// </remarks>
    /// <param name="inner">The real output, or null to only measure.</param>
    /// <param name="registry">Where the read-back's processor comes from; null measures memory frames only.</param>
    /// <returns>The measuring output.</returns>
    public IVideoSink WrapVideo(IVideoSink? inner = null, MediaCodecRegistry? registry = null) =>
        new VideoTap(this, inner, registry);

    /// <summary>An audio output that measures, then hands frames to <paramref name="inner"/>.</summary>
    /// <param name="inner">The real output, or null to only measure.</param>
    /// <returns>The measuring output.</returns>
    public IAudioSink WrapAudio(IAudioSink? inner = null) => new AudioTap(this, inner);

    /// <summary>Forgets what has been measured, to measure the steady state after a session settles.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _flashes.Clear();
            _clicks.Clear();
            _latencyCount = 0;
            _latencyTicks = 0;
            _latencyMin = TimeSpan.MaxValue;
            _latencyMax = TimeSpan.MinValue;
            _latencyMaxAt = null;
            _firstFrameAt = null;
            _settledMax = TimeSpan.Zero;
            _settledMaxAt = null;
            _unreadable = 0;
            _withAlpha = 0;
        }
    }

    /// <summary>What has been measured so far.</summary>
    /// <returns>The measurement.</returns>
    public TestSignalMeasurement Measure()
    {
        lock (_gate)
        {
            // Flashes and clicks are both in time order, so one pass pairs each flash with the click
            // within half a second of it, the same second's.
            var window = TimeSpan.FromMilliseconds(500);
            int count = 0;
            long ticks = 0;
            TimeSpan min = TimeSpan.MaxValue;
            TimeSpan max = TimeSpan.MinValue;
            int next = 0;
            foreach (MediaTime flash in _flashes)
            {
                while (next < _clicks.Count && _clicks[next] - flash <= -window)
                {
                    next++;
                }

                if (next < _clicks.Count && (_clicks[next] - flash).Duration() < window)
                {
                    TimeSpan offset = _clicks[next] - flash;
                    count++;
                    ticks += offset.Ticks;
                    min = offset < min ? offset : min;
                    max = offset > max ? offset : max;
                }
            }

            return new TestSignalMeasurement(
                count,
                count > 0 ? TimeSpan.FromTicks(ticks / count) : TimeSpan.Zero,
                count > 0 ? min : TimeSpan.Zero,
                count > 0 ? max : TimeSpan.Zero,
                _latencyCount,
                _latencyCount > 0
                    ? TimeSpan.FromTicks(_latencyTicks / _latencyCount)
                    : TimeSpan.Zero,
                _latencyCount > 0 ? _latencyMin : TimeSpan.Zero,
                _latencyCount > 0 ? _latencyMax : TimeSpan.Zero,
                _latencyMaxAt,
                _settledMax,
                _settledMaxAt,
                _unreadable,
                _withAlpha
            );
        }
    }

    /// <summary>
    /// Notes one video picture shown at <paramref name="at"/>: a flash when its centre is white, and its
    /// barcode's latency when <paramref name="received"/> says when it reached this machine. The barcode also tells how
    /// far from its second the flash was drawn, which is taken out of the offset.
    /// </summary>
    /// <param name="luma">The picture's luma plane.</param>
    /// <param name="stride">The bytes from one luma row to the next.</param>
    /// <param name="size">The picture's size.</param>
    /// <param name="at">When the picture was shown: its arrival, or its presentation time in a recording.</param>
    /// <param name="received">
    /// The wall time it reached this machine, for the latency; null for a recording, which has none.
    /// </param>
    public void ObserveVideo(
        ReadOnlySpan<byte> luma,
        int stride,
        VideoSize size,
        MediaTime at,
        DateTimeOffset? received
    ) => Observe(luma, stride, 1, size, at, received);

    /// <summary>Notes audio starting at <paramref name="at"/>: a click where it turns loud after silence.</summary>
    /// <param name="samples">Interleaved samples in [-1, 1].</param>
    /// <param name="channels">The channels interleaved; the first is read.</param>
    /// <param name="sampleRate">The sample rate.</param>
    /// <param name="at">When the first sample plays: its arrival, or its presentation time in a recording.</param>
    public void ObserveAudio(
        ReadOnlySpan<float> samples,
        int channels,
        int sampleRate,
        MediaTime at
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        int count = samples.Length / channels;
        int onset = -1;
        for (int i = 0; i < count; i++)
        {
            bool loud = Math.Abs(samples[i * channels]) > ClickThreshold;
            if (loud && !_clicking && _silentSamples > sampleRate / 10 && onset < 0)
            {
                onset = i;
            }

            _clicking = loud || (_clicking && _silentSamples < sampleRate / 100);
            _silentSamples = loud ? 0 : _silentSamples + 1;
        }

        if (onset >= 0)
        {
            lock (_gate)
            {
                _clicks.Add(at + new ClockRate(sampleRate).ToTimeSpan(onset));
            }
        }
    }

    [LoggerMessage(
        2950,
        LogLevel.Warning,
        "No processor reads {Format} {Storage} frames back into memory, so the test signal in them is not measured; the output still shows them."
    )]
    private static partial void LogNotReadBack(
        ILogger logger,
        PixelFormat format,
        VideoStorageKind storage
    );

    // How far a flash's frame was made from the whole second its click is at, before it or after. A source that could not
    // make every frame flashes late, which is no offset of the link.
    private static TimeSpan PastSecond(DateTimeOffset made)
    {
        long ticks = made.Ticks % TimeSpan.TicksPerSecond;
        return TimeSpan.FromTicks(
            ticks < TimeSpan.TicksPerSecond / 2 ? ticks : ticks - TimeSpan.TicksPerSecond
        );
    }

    private void Observe(
        ReadOnlySpan<byte> luma,
        int stride,
        int step,
        VideoSize size,
        MediaTime at,
        DateTimeOffset? received
    )
    {
        // A recording was made within years of now, which is near enough to restore the barcode's upper bits.
        DateTimeOffset now = received ?? _time.GetUtcNow();
        DateTimeOffset? made = TestSignalGenerator.TryReadBarcode(
            luma,
            stride,
            step,
            size,
            now,
            out DateTimeOffset sent
        )
            ? sent
            : null;
        TimeSpan? latency =
            received is not null && now - made is { } age && age.Duration() <= MaxLatency
                ? age
                : null;

        // The centre of the frame is white in a flash and dark otherwise.
        long sum = 0;
        int samples = 0;
        for (int y = size.Height * 3 / 8; y < size.Height * 5 / 8; y += 4)
        {
            for (int x = size.Width * 3 / 8; x < size.Width * 5 / 8; x += 4)
            {
                sum += luma[(y * stride) + (x * step)];
                samples++;
            }
        }

        bool flash = samples > 0 && sum / samples > 180;
        lock (_gate)
        {
            if (latency is { } value)
            {
                _latencyCount++;
                _latencyTicks += value.Ticks;
                _latencyMin = value < _latencyMin ? value : _latencyMin;
                if (value > _latencyMax)
                {
                    _latencyMax = value;
                    _latencyMaxAt = now;
                }

                _firstFrameAt ??= now;
                if (
                    now - _firstFrameAt >= StartUp
                    && (_settledMaxAt is null || value > _settledMax)
                )
                {
                    _settledMax = value;
                    _settledMaxAt = now;
                }
            }
            else if (received is not null)
            {
                _unreadable++;
            }

            if (flash && !_flashing)
            {
                _flashes.Add(made is { } drawn ? at - PastSecond(drawn) : at);
            }

            _flashing = flash;
        }
    }

    private void OnVideo(in VideoFrame frame)
    {
        if (!IsRead(in frame))
        {
            return;
        }

        _ = frame.Storage.TryGetValue(out CpuImage image);
        // The picture is the visible part; a decoder's surface may be larger than it.
        VideoRect visible = frame.Format.VisibleRect;
        int stride = image.Planes[0].Stride;
        (int left, int top) = PlaneLayout.Origin(frame.Format.PixelFormat, 0, visible);
        ReadOnlySpan<byte> picture = frame.GetPlane(0)[((top * stride) + left)..];
        VideoSize size = new(visible.Width, visible.Height);
        MediaTime at = _clock.Now;
        DateTimeOffset received = _time.GetUtcNow();
        if (frame.Format.PixelFormat == PixelFormat.Bgra)
        {
            ObserveBgra(picture, stride, size, at, received);
        }
        else
        {
            ObserveVideo(picture, stride, size, at, received);
        }
    }

    // Whether the analyzer reads a frame where it is.
    private bool IsRead(in VideoFrame frame) =>
        frame.Storage.Kind == VideoStorageKind.Cpu
        && Analyzed.PixelFormats.Contains(frame.Format.PixelFormat);

    private void ObserveBgra(
        ReadOnlySpan<byte> pixels,
        int stride,
        VideoSize size,
        MediaTime at,
        DateTimeOffset received
    )
    {
        // The signal is grey, so its green is the luma, stretched to the full range.
        Observe(pixels[1..], stride, 4, size, at, received);
        if (TestSignalGenerator.HasAlpha(pixels, stride, size))
        {
            lock (_gate)
            {
                _withAlpha++;
            }
        }
    }

    private void OnAudio(in AudioFrame frame)
    {
        MediaTime now = _clock.Now;
        AudioFormat format = frame.Format;
        if (format.SampleFormat == SampleFormat.F32)
        {
            ObserveAudio(frame.Floats, format.Channels, format.SampleRate, now);
            return;
        }

        int count = frame.SampleCount * format.Channels;
        float[] converted = ArrayPool<float>.Shared.Rent(count);
        try
        {
            Span<float> samples = converted.AsSpan(0, count);
            TensorPrimitives.ConvertChecked(frame.Shorts[..count], samples);
            TensorPrimitives.Multiply(samples, 1f / 32768, samples);
            ObserveAudio(samples, format.Channels, format.SampleRate, now);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(converted);
        }
    }

    // Constraints are read through, as the output may change them.
    private sealed class VideoTap(
        TestSignalAnalyzer analyzer,
        IVideoSink? inner,
        MediaCodecRegistry? registry
    ) : IVideoSink, IDisposable
    {
        // Read-backs come back to their own consumer: the tap's OnFrame is the output's, and an explicit
        // IVideoFrameConsumer.OnFrame on the tap would take the frames meant for the output as well.
        private readonly ReadBackConsumer _readBack = new(analyzer);
        private IVideoProcessor? _reader;
        private VideoStreamDescription? _readFor;
        private bool _readFailed;

        public VideoConstraints Constraints => inner?.Constraints ?? analyzer.Analyzed;

        public TimeSpan? OutputLatency => inner?.OutputLatency;

        public void OnFrame(in VideoFrame frame)
        {
            // Anything the analyzer does not read where it is, such as a GPU texture, is read back.
            if (analyzer.IsRead(in frame))
            {
                analyzer.OnVideo(in frame);
            }
            else if (registry is not null)
            {
                ReadBack(in frame);
            }

            inner?.OnFrame(in frame);
        }

        // Frames go through OnFrame while GPU frames are measured, so a processor does not draw them
        // past the tap.
        public VideoRenderResult Render<TState>(
            VideoFormat format,
            scoped in TState state,
            VideoTargetRenderer<TState> render
        )
            where TState : allows ref struct =>
            registry is null && inner is not null
                ? inner.Render(format, in state, render)
                : VideoRenderResult.Unavailable;

        // The output is its owner's to dispose.
        public void Dispose()
        {
            _reader?.Dispose();
            _reader = null;
        }

        // The picture at the width that keeps eight pixels to a barcode cell; null when it is that small
        // already.
        private static VideoSize? Reduced(VideoSize size)
        {
            const int BarcodeWidth = TestSignalGenerator.BarcodeBits * 8;
            if (size.Width <= BarcodeWidth)
            {
                return null;
            }

            int height =
                (int)
                    Math.Round(
                        size.Height * (double)BarcodeWidth / size.Width / 2,
                        MidpointRounding.ToEven
                    ) * 2;
            return new VideoSize(BarcodeWidth, Math.Max(height, 2));
        }

        private void ReadBack(in VideoFrame frame)
        {
            VideoStreamDescription description = new(
                frame.Storage.Kind,
                frame.Format.PixelFormat,
                new VideoSize(frame.Format.VisibleRect.Width, frame.Format.VisibleRect.Height),
                frame.Storage.Device
            );
            if (description != _readFor)
            {
                _reader?.Dispose();
                _reader = null;
                _readFor = description;
                // The barcode and the flash scale with the picture (a cell is a fortieth of the width),
                // so a small copy is read back where a processor scales on the way: a few hundred
                // kilobytes a second instead of the whole picture.
                // ! A tap without a registry takes only frames in memory.
                _readFailed =
                    !(
                        Reduced(description.Size) is { } reduced
                        && registry!.TryCreateVideoProcessor(
                            description,
                            new VideoProcessing(analyzer.Analyzed, reduced),
                            out _reader
                        )
                    )
                    && !registry!.TryCreateVideoProcessor(
                        description,
                        new VideoProcessing(analyzer.Analyzed),
                        out _reader
                    );
                if (_readFailed)
                {
                    LogNotReadBack(analyzer._logger, description.PixelFormat, description.Storage);
                }
            }

            // A GPU no processor reads back from is not measured; the output still shows it.
            if (!_readFailed)
            {
                // ! Reading back has not failed, so there is a reader.
                _reader!.Process(in frame, _readBack);
            }
        }
    }

    // The analyzer takes the read-back, as it takes a frame in memory.
    private sealed class ReadBackConsumer(TestSignalAnalyzer analyzer) : IVideoFrameConsumer
    {
        public void OnFrame(in VideoFrame frame) => analyzer.OnVideo(in frame);
    }

    private sealed class AudioTap(TestSignalAnalyzer analyzer, IAudioSink? inner) : IAudioSink
    {
        public AudioConstraints Constraints => inner?.Constraints ?? _analyzedAudio;

        public TimeSpan? OutputLatency => inner?.OutputLatency;

        public void OnFrame(in AudioFrame frame)
        {
            analyzer.OnAudio(in frame);
            inner?.OnFrame(in frame);
        }
    }
}
