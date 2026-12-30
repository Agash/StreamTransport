using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Codecs.FFmpeg.Tests;

/// <summary>The rate ceiling of an encoder with an alpha layer is learned from what the encoder refuses.</summary>
[TestClass]
public sealed class AlphaLayerCeilingTests
{
    private static readonly VideoSize _size = new(1920, 1080);

    [TestMethod]
    public void For_RateAboveWhatIsNeeded_IsTheRate() =>
        Assert.AreEqual(
            5_000_000,
            new AlphaLayerCeiling().For(new RateTarget(5_000_000, 60), _size)
        );

    [TestMethod]
    public void TryRaise_AfterARefusal_DoublesTheCeilingForEverySize()
    {
        AlphaLayerCeiling ceiling = new();
        long refused = ceiling.For(new RateTarget(100_000, 60), _size);
        long smaller = ceiling.For(new RateTarget(1, 30), new VideoSize(640, 360));

        Assert.IsTrue(ceiling.TryRaise(refused, _size, 60));

        Assert.AreEqual(2.0, ceiling.Scale, 0.01);
        Assert.AreEqual(2.0 * refused, ceiling.For(new RateTarget(100_000, 60), _size), 2);
        Assert.AreEqual(
            2.0 * smaller,
            ceiling.For(new RateTarget(1, 30), new VideoSize(640, 360)),
            2
        );
    }

    [TestMethod]
    public void TryRaise_CeilingAlreadyHigh_Refuses()
    {
        AlphaLayerCeiling ceiling = new();

        Assert.IsFalse(
            ceiling.TryRaise(20_000_000, _size, 60),
            "a frame that large is refused for another reason"
        );
        Assert.AreEqual(1.0, ceiling.Scale);
    }

    [TestMethod]
    [DataRow(0, 8_000_000)]
    [DataRow(2, 4_000_000)]
    [DataRow(4, 2_000_000)]
    public void Fallen_AfterSomeTime_HalvesEveryTwoSeconds(int seconds, int expected) =>
        Assert.AreEqual(
            expected,
            AlphaLayerCeiling.Fallen(8_000_000, TimeSpan.FromSeconds(seconds)),
            1
        );

    // Starts far below what any encoder can work under, so it shows the encoder's own answer and not the
    // guess of the machine it was measured on.
    [TestMethod]
    public void Encode_CeilingTooLow_IsRaisedUntilTheEncoderWorks()
    {
        const int Frames = 360;
        AlphaLayerCeiling ceiling = new(scale: 0.05);
        Collector collector = new();
        using IVideoEncoder encoder = Encoder(ceiling, new RateTarget(50_000, 60));
        Encode(encoder, 0, Frames, collector);
        encoder.Flush(collector);

        Assert.IsGreaterThan(
            0.05,
            ceiling.Scale,
            "the encoder worked under a ceiling it cannot keep"
        );
        Assert.AreEqual(
            60,
            CountFrom(collector, Frames - 60),
            $"frames were still refused at scale {ceiling.Scale}"
        );
    }

    // A link that suddenly carries a quarter: the ceiling holds over a second, in which the encoder has
    // already sent more than the new rate allows. The picture itself codes at 1.5 Mbit/s and up.
    [TestMethod]
    [DataRow(8_000_000, 1_500_000)]
    [DataRow(12_000_000, 2_000_000)]
    public void Reconfigure_RateFallsSuddenly_NoFrameIsRefused(int before, int after)
    {
        const int Frames = 240;
        AlphaLayerCeiling ceiling = new();
        Collector collector = new();
        using IVideoEncoder encoder = Encoder(ceiling, new RateTarget(before, 60));
        Encode(encoder, 0, Frames / 2, collector);
        encoder.Reconfigure(new RateTarget(after, 60));
        Encode(encoder, Frames / 2, Frames, collector);
        encoder.Flush(collector);

        Assert.AreEqual(1.0, ceiling.Scale, "a frame was refused");
        Assert.HasCount(Frames, collector.Units);
    }

    // A link that all but stops, time and again: the rate falls in steps within a second to less than the encoder
    // sends for any picture.
    [TestMethod]
    [DataRow(60)]
    [DataRow(30)]
    [Timeout(120_000, CooperativeCancellation = true)]
    public void Reconfigure_RateFallsBelowWhatTheEncoderSends_NoFrameIsRefused(int framesPerSecond)
    {
        const int Cycle = 150;
        const int Frames = Cycle * 10;
        (int Frame, long Rate)[] steps =
        [
            (0, 300_000),
            (15, 1_500_000),
            (30, 8_000_000),
            (90, 1_480_000),
            (115, 1_070_000),
            (128, 530_000),
            (129, 150_000),
        ];
        AlphaLayerCeiling ceiling = new();
        Collector collector = new();
        using IVideoEncoder encoder = Encoder(ceiling, new RateTarget(300_000, framesPerSecond));
        for (int start = 0; start < Frames; start += Cycle)
        {
            for (int i = 0; i < steps.Length; i++)
            {
                encoder.Reconfigure(new RateTarget(steps[i].Rate, framesPerSecond));
                int end = i + 1 < steps.Length ? steps[i + 1].Frame : Cycle;
                Encode(encoder, start + steps[i].Frame, start + end, collector, framesPerSecond);
            }
        }

        encoder.Flush(collector);

        Assert.AreEqual(1.0, ceiling.Scale, "a frame was refused");
        Assert.HasCount(Frames, collector.Units);
    }

    // The rate changes whenever feedback arrives, also while a frame is being encoded.
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task Reconfigure_WhileFramesAreEncoded_NoFrameIsRefused()
    {
        const int Frames = 600;
        AlphaLayerCeiling ceiling = new();
        Collector collector = new();
        using IVideoEncoder encoder = Encoder(ceiling, new RateTarget(3_000_000, 60));
        using CancellationTokenSource stop = new();
        var changes = Task.Run(
            () =>
            {
                Random random = new(5);
                while (!stop.IsCancellationRequested)
                {
                    encoder.Reconfigure(
                        new RateTarget(random.NextInt64(2_000_000, 10_000_000), 60)
                    );
                }
            },
            TestContext.CancellationToken
        );
        Encode(encoder, 0, Frames, collector);
        await stop.CancelAsync();
        await changes;
        encoder.Flush(collector);

        Assert.AreEqual(1.0, ceiling.Scale, "a frame was refused");
        Assert.HasCount(Frames, collector.Units);
    }

    private static int CountFrom(Collector collector, int frame)
    {
        MediaTime from = TimeOf(frame);
        return collector.Units.Count(u => u.Timestamp.Time >= from);
    }

    private static MediaTime TimeOf(int frame, int framesPerSecond = 60) =>
        new(frame * 1_000_000_000L / framesPerSecond);

    private static IVideoEncoder Encoder(AlphaLayerCeiling ceiling, RateTarget rate)
    {
        FFmpegVideoEncoderFactory factory = new(
            EncoderBackend.VideoToolbox,
            options: null,
            loggerFactory: null,
            meterFactory: null,
            timeProvider: null,
            ceiling
        );
        VideoCodecFormat format = new(VideoCodecId.H265);
        if (!OperatingSystem.IsMacOS() || factory.QueryCapabilities(format, device: null) is null)
        {
            Assert.Inconclusive("Only VideoToolbox codes an alpha layer.");
        }

        return factory.Create(
            new VideoEncoderConfiguration(format, _size, rate) { Alpha = AlphaLayout.Layer },
            device: null
        );
    }

    private static void Encode(
        IVideoEncoder encoder,
        int from,
        int to,
        Collector collector,
        int framesPerSecond = 60
    )
    {
        byte[] pixels = new byte[PlaneLayout.PackedSize(PixelFormat.Bgra, _size)];
        for (int i = from; i < to; i++)
        {
            Draw(pixels, i);
            VideoFrame frame = new(
                new CpuImage(PlaneLayout.Packed(PixelFormat.Bgra, _size)),
                new VideoFormat(PixelFormat.Bgra, _size.Width, _size.Height),
                MediaTimestamp.Observed(TimeOf(i, framesPerSecond)),
                pixels
            );
            encoder.Encode(in frame, new EncodeRequest(Keyframe: i == 0), collector);
        }
    }

    // A noisy opaque bar moving over a transparent picture.
    private static void Draw(Span<byte> pixels, int index)
    {
        pixels.Clear();
        Random noise = new(index);
        int left = index * 30 % (_size.Width - 120);
        for (int y = _size.Height / 4; y < _size.Height; y++)
        {
            Span<byte> bar = pixels.Slice(((y * _size.Width) + left) * 4, 120 * 4);
            noise.NextBytes(bar);
            for (int x = 3; x < bar.Length; x += 4)
            {
                bar[x] = 255;
            }
        }
    }

    public TestContext TestContext { get; set; }
}
