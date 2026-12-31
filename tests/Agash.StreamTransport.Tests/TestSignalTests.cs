using Agash.StreamTransport.Media;
using Agash.StreamTransport.TestSignal;

namespace Agash.StreamTransport.Tests;

[TestClass]
public sealed class TestSignalTests
{
    public TestContext TestContext { get; set; }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Signal_StraightIntoTheAnalyzer_IsAlignedAndQuick()
    {
        var generator = new TestSignalGenerator();
        var watch = new AnalyzerWatch(new TestSignalAnalyzer());
        TestSignalAnalyzer analyzer = watch.Analyzer;
        using IVideoInput video = await new TestSignalVideoInputProvider(generator).OpenAsync(
            new VideoInputInfo("test", "signal", "Test signal", MediaInputKind.Generated, []),
            new VideoInputRequest { Size = new VideoSize(640, 360), FrameRate = 30 },
            CancellationToken.None
        );
        using IAudioInput audio = await new TestSignalAudioInputProvider(generator).OpenAsync(
            new AudioInputInfo("test", "signal", "Test signal", MediaInputKind.Generated),
            CancellationToken.None
        );

        // Straight in, nothing plays the media out by its timestamps, so the streams are compared at their
        // capture times: what a receiver lines them up by (RFC 3550 section 6.4.1).
        using (video.Connect(watch.ObserveVideoAtCapture(), VideoConstraints.Cpu(PixelFormat.Nv12)))
        using (audio.Connect(watch.ObserveAudioAtCapture()))
        {
            await watch.UntilAsync(
                m => m.Pairs >= 3,
                TimeSpan.FromSeconds(15),
                TestContext.CancellationToken
            );
        }

        TestSignalMeasurement measured = analyzer.Measure();
        Assert.IsLessThan(3, measured.MinOffset.Duration().TotalMilliseconds, measured.ToString());
        Assert.IsLessThan(3, measured.MaxOffset.Duration().TotalMilliseconds, measured.ToString());
        Assert.IsLessThan(45, measured.MeanLatency.TotalMilliseconds, measured.ToString());
        Assert.IsGreaterThan(
            -5,
            measured.MinLatency.TotalMilliseconds,
            "the barcode reads the wall time it was made at"
        );
    }

    // 60 a second are 16.67 ms apart; a timer of whole milliseconds sends 62.5, and a rate cap then takes frames out.
    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Video_AtSixtyASecond_IsNotFaster()
    {
        const int Count = 121;
        using IVideoInput video = await new TestSignalVideoInputProvider(
            new TestSignalGenerator()
        ).OpenAsync(
            new VideoInputInfo("test", "signal", "Test signal", MediaInputKind.Generated, []),
            new VideoInputRequest { Size = new VideoSize(320, 180), FrameRate = 60 },
            CancellationToken.None
        );
        CaptureTimes times = new(Count);
        using (video.Connect(times, VideoConstraints.Cpu(PixelFormat.Nv12)))
        {
            (MediaTime first, MediaTime last) = await times.Taken;

            // The first may be late by up to a frame.
            Assert.IsGreaterThan((Count - 2) / 60d, (last - first).TotalSeconds);
        }
    }

    // What is measured on the picture is read the same with grain in it.
    [TestMethod]
    public void Grain_ChangesEveryPictureAndLeavesWhatIsMeasured()
    {
        TestSignalGenerator generator = new();
        VideoSize size = new(640, 360);
        int below = size.Width * size.Height * 3 / 4;
        MediaTime time = generator.Origin + TimeSpan.FromMilliseconds(1234);
        byte[] first = Picture(time, grain: true);
        byte[] second = Picture(time + TimeSpan.FromMilliseconds(16), grain: true);

        Assert.IsTrue(
            first.AsSpan(0, below).SequenceEqual(Picture(time, grain: false).AsSpan(0, below))
        );
        Assert.IsFalse(
            first.AsSpan(below, size.Width).SequenceEqual(second.AsSpan(below, size.Width))
        );

        byte[] Picture(MediaTime at, bool grain)
        {
            byte[] picture = new byte[size.Width * size.Height * 3 / 2];
            int luma = size.Width * size.Height;
            generator.Draw(
                picture.AsSpan(0, luma),
                picture.AsSpan(luma),
                size,
                at,
                flash: true,
                grain
            );
            return picture;
        }
    }

    [TestMethod]
    public void Barcode_RoundTripsTheWallTime()
    {
        var generator = new TestSignalGenerator();
        VideoSize size = new(640, 360);
        byte[] picture = new byte[size.Width * size.Height * 3 / 2];
        MediaTime time = generator.Origin + TimeSpan.FromMilliseconds(1234);

        generator.Draw(
            picture.AsSpan(0, size.Width * size.Height),
            picture.AsSpan(size.Width * size.Height),
            size,
            time,
            flash: false
        );
        Assert.IsTrue(
            TestSignalGenerator.TryReadBarcode(
                picture,
                size.Width,
                size,
                TimeProvider.System.GetUtcNow(),
                out DateTimeOffset read
            )
        );

        Assert.AreEqual(
            generator.WallTime(time).ToUnixTimeMilliseconds(),
            read.ToUnixTimeMilliseconds()
        );
    }

    // Frames that fall half a frame from the second, where a late one leaves none within half a frame of it.
    [TestMethod]
    [DataRow(0)]
    [DataRow(8)]
    [DataRow(9)]
    public void IsFlash_UnevenFrames_FlashOnceASecond(int phase)
    {
        TestSignalGenerator generator = new();
        var period = TimeSpan.FromSeconds(1 / 60.0);
        Random random = new(phase);
        MediaTime previous = generator.Origin + TimeSpan.FromMilliseconds(500);
        List<double> flashes = [];
        for (int i = 31; i < 631; i++)
        {
            MediaTime time =
                generator.Origin
                + (i * period)
                + TimeSpan.FromMilliseconds(phase + (random.NextDouble() * 6));
            if (generator.IsFlash(previous, time, period))
            {
                flashes.Add((time - generator.Origin).TotalSeconds);
            }

            previous = time;
        }

        Assert.HasCount(10, flashes);
        for (int second = 1; second <= 10; second++)
        {
            Assert.AreEqual(second, flashes[second - 1], 0.025);
        }
    }

    // A busy source draws the flash late, or half a frame early; neither is an offset between the streams.
    [TestMethod]
    [DataRow(-16, false)]
    [DataRow(0, false)]
    [DataRow(100, false)]
    [DataRow(100, true)]
    public void Measure_FlashDrawnOffItsSecond_IsNoOffset(int drawnLate, bool recorded)
    {
        VideoSize size = new(640, 360);
        TestSignalGenerator generator = new();
        TestSignalAnalyzer analyzer = new();
        var videoDelay = TimeSpan.FromMilliseconds(70);
        var audioDelay = TimeSpan.FromMilliseconds(50);
        MediaTime second = generator.Origin + TimeSpan.FromSeconds(2);
        MediaTime drawn = second + TimeSpan.FromMilliseconds(drawnLate);
        byte[] picture = new byte[size.Width * size.Height * 3 / 2];
        int luma = size.Width * size.Height;
        generator.Draw(picture.AsSpan(0, luma), picture.AsSpan(luma), size, drawn, flash: true);
        float[] click = new float[4800];
        TestSignalGenerator.Fill(click, 1, 48_000, 2 * 48_000);

        analyzer.ObserveVideo(
            picture,
            size.Width,
            size,
            drawn + videoDelay,
            recorded ? null : generator.WallTime(drawn + videoDelay)
        );
        analyzer.ObserveAudio(click, 1, 48_000, second + audioDelay);

        TestSignalMeasurement measured = analyzer.Measure();
        Assert.AreEqual(1, measured.Pairs);
        Assert.AreEqual(-20, measured.MeanOffset.TotalMilliseconds, 1.5);
        Assert.AreEqual(recorded ? 0 : 1, measured.Frames);
        Assert.AreEqual(0, measured.Unreadable);
    }

    [TestMethod]
    public void DrawBgra_BackgroundIsTransparentAndTheBarcodeOpaque()
    {
        var generator = new TestSignalGenerator();
        VideoSize size = new(640, 360);
        byte[] scratch = new byte[size.Width * size.Height * 3 / 2];
        byte[] pixels = new byte[size.Width * size.Height * 4];

        generator.DrawBgra(
            pixels,
            size.Width * 4,
            scratch,
            size,
            generator.Origin + TimeSpan.FromMilliseconds(500),
            flash: false
        );

        // The barcode's first row is opaque; the middle of the picture, away from the bar, is not.
        Assert.AreEqual(255, pixels[3]);
        int background = (size.Height / 2 * size.Width * 4) + (2 * 4);
        Assert.AreEqual(0, pixels[background + 3]);
        Assert.AreEqual(pixels[background], pixels[background + 1], "grey keeps B, G and R equal");

        // The NV12 drawing it came from still carries the wall time.
        Assert.IsTrue(
            TestSignalGenerator.TryReadBarcode(
                scratch,
                size.Width,
                size,
                TimeProvider.System.GetUtcNow(),
                out _
            )
        );
    }

    [TestMethod]
    public void Barcode_IsNotReadFromAnotherPicture()
    {
        VideoSize size = new(640, 360);
        byte[] grey = [.. Enumerable.Repeat((byte)128, size.Width * size.Height)];

        Assert.IsFalse(
            TestSignalGenerator.TryReadBarcode(
                grey,
                size.Width,
                size,
                TimeProvider.System.GetUtcNow(),
                out _
            )
        );
    }

    [TestMethod]
    public void Analyzer_CountsFramesWithoutTheSignalAsUnreadable()
    {
        var analyzer = new TestSignalAnalyzer();
        IVideoSink sink = analyzer.WrapVideo();
        VideoSize size = new(640, 360);
        byte[] picture = [.. Enumerable.Repeat((byte)128, size.Width * size.Height * 3 / 2)];
        var frame = VideoFrame.FromPlanes(
            new VideoFormat(PixelFormat.Nv12, size.Width, size.Height),
            MediaTimestamp.Captured(new MediaTime(0)),
            picture.AsSpan(0, size.Width * size.Height),
            size.Width,
            picture.AsSpan(size.Width * size.Height),
            size.Width
        );

        sink.OnFrame(in frame);
        TestSignalMeasurement measured = analyzer.Measure();

        Assert.AreEqual(0, measured.Frames);
        Assert.AreEqual(1, measured.Unreadable);
    }

    // The largest latency says when it was, and a slow start is told apart from a slow frame later.
    [TestMethod]
    public void Measure_SaysWhenTheSlowestFrameWas_AndTellsTheStartApart()
    {
        VideoSize size = new(640, 360);
        TestSignalGenerator generator = new();
        TestSignalAnalyzer analyzer = new();
        byte[] picture = new byte[size.Width * size.Height * 3 / 2];
        DateTimeOffset start = generator.WallOrigin + TimeSpan.FromSeconds(1);
        Show(TimeSpan.Zero, 400);
        Show(TimeSpan.FromSeconds(1), 40);
        Assert.IsNull(analyzer.Measure().SettledMaxLatencyAt);
        Show(TimeSpan.FromSeconds(7), 90);
        Show(TimeSpan.FromSeconds(8), 40);

        TestSignalMeasurement measured = analyzer.Measure();

        Assert.AreEqual(4, measured.Frames);
        Assert.AreEqual(400, measured.MaxLatency.TotalMilliseconds, 1);
        Assert.AreEqual(start + TimeSpan.FromMilliseconds(400), measured.MaxLatencyAt);
        Assert.AreEqual(90, measured.SettledMaxLatency.TotalMilliseconds, 1);
        Assert.AreEqual(
            start + TimeSpan.FromSeconds(7) + TimeSpan.FromMilliseconds(90),
            measured.SettledMaxLatencyAt
        );

        void Show(TimeSpan sent, int latency)
        {
            MediaTime at = generator.Origin + TimeSpan.FromSeconds(1) + sent;
            generator.Draw(
                picture.AsSpan(0, size.Width * size.Height),
                picture.AsSpan(size.Width * size.Height),
                size,
                at,
                flash: false
            );
            analyzer.ObserveVideo(
                picture,
                size.Width,
                size,
                at,
                start + sent + TimeSpan.FromMilliseconds(latency)
            );
        }
    }

    private sealed class CaptureTimes(int count) : IVideoFrameConsumer
    {
        private readonly TaskCompletionSource<(MediaTime First, MediaTime Last)> _taken = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private MediaTime _first;
        private int _seen;

        public Task<(MediaTime First, MediaTime Last)> Taken => _taken.Task;

        public void OnFrame(in VideoFrame frame)
        {
            if (_seen++ == 0)
            {
                _first = frame.Timestamp.Time;
            }
            else if (_seen == count)
            {
                _ = _taken.TrySetResult((_first, frame.Timestamp.Time));
            }
        }
    }
}
