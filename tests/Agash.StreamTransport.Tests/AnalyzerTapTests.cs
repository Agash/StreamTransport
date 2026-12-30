using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.TestSignal;

namespace Agash.StreamTransport.Tests;

/// <summary>
/// The analyzer's video tap sits in front of a real output: every frame still reaches the output, and
/// a frame the analyzer cannot read in place (RGB, or a GPU texture) is measured through a read-back.
/// </summary>
[TestClass]
public sealed class AnalyzerTapTests
{
    private static readonly VideoSize _size = new(64, 32);

    [TestMethod]
    public void Tap_FrameNotInYuv_ReachesTheOutputAndIsReadBack()
    {
        TestSignalAnalyzer analyzer = new();
        ReadBackFactory factory = new();
        MediaCodecRegistry registry = new([], [], [factory], [], [], logger: null);
        RecordingSink output = new();
        IVideoSink tap = analyzer.WrapVideo(output, registry);

        // A processor hands its output to the tap as a consumer, as the receive path's processors do.
        IVideoFrameConsumer consumer = tap;
        consumer.OnFrame(Frame(PixelFormat.Bgra));

        Assert.AreSequenceEqual([PixelFormat.Bgra], [.. output.Received]);
        Assert.AreEqual(1, factory.Processed, "the BGRA frame was read back for the analyzer");
        Assert.AreEqual(
            1,
            analyzer.Measure().Unreadable,
            "the analyzer saw the read-back (a blank picture has no barcode)"
        );
        ((IDisposable)tap).Dispose();
    }

    [TestMethod]
    public void Tap_FrameInNv12_IsMeasuredInPlace()
    {
        TestSignalAnalyzer analyzer = new();
        ReadBackFactory factory = new();
        MediaCodecRegistry registry = new([], [], [factory], [], [], logger: null);
        RecordingSink output = new();
        IVideoSink tap = analyzer.WrapVideo(output, registry);

        tap.OnFrame(Frame(PixelFormat.Nv12));

        Assert.AreSequenceEqual([PixelFormat.Nv12], [.. output.Received]);
        Assert.AreEqual(0, factory.Processed, "NV12 in memory needs no read-back");
        Assert.AreEqual(1, analyzer.Measure().Unreadable);
        ((IDisposable)tap).Dispose();
    }

    [TestMethod]
    public void Tap_PictureInsideALargerFrame_ReadsTheBarcodeOfTheVisiblePart()
    {
        VideoSize size = new(640, 360);
        VideoSize coded = new(768, 416);
        VideoRect visible = new(32, 16, size.Width, size.Height);
        TestSignalGenerator generator = new();
        byte[] picture = new byte[PlaneLayout.PackedSize(PixelFormat.Nv12, size)];
        generator.Draw(
            picture.AsSpan(0, size.Width * size.Height),
            picture.AsSpan(size.Width * size.Height),
            size,
            generator.Origin
                + (TimeProvider.System.GetUtcNow() - generator.WallTime(generator.Origin)),
            flash: false
        );
        byte[] pixels = new byte[PlaneLayout.PackedSize(PixelFormat.Nv12, coded)];
        new Random(7).NextBytes(pixels);
        for (int y = 0; y < size.Height; y++)
        {
            picture
                .AsSpan(y * size.Width, size.Width)
                .CopyTo(pixels.AsSpan(((visible.Y + y) * coded.Width) + visible.X));
        }

        TestSignalAnalyzer analyzer = new();
        IVideoSink tap = analyzer.WrapVideo();
        tap.OnFrame(
            new VideoFrame(
                new CpuImage(PlaneLayout.Packed(PixelFormat.Nv12, coded)),
                new VideoFormat(PixelFormat.Nv12, coded, visible),
                MediaTimestamp.Captured(MediaTime.Zero),
                pixels,
                VideoColor.Bt709
            )
        );

        TestSignalMeasurement measured = analyzer.Measure();
        Assert.AreEqual(0, measured.Unreadable, measured.ToString());
        ((IDisposable)tap).Dispose();
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Tap_MeasuringAlpha_CountsOnlyFramesThatKeptIt(bool kept)
    {
        VideoSize size = new(640, 360);
        TestSignalGenerator generator = new();
        byte[] pixels = new byte[size.Width * size.Height * 4];
        generator.DrawBgra(
            pixels,
            size.Width * 4,
            new byte[PlaneLayout.PackedSize(PixelFormat.Nv12, size)],
            size,
            generator.Origin
                + (TimeProvider.System.GetUtcNow() - generator.WallTime(generator.Origin)),
            flash: false
        );
        for (int i = 3; !kept && i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
        }

        TestSignalAnalyzer analyzer = new() { MeasuresAlpha = true };
        IVideoSink tap = analyzer.WrapVideo();
        tap.OnFrame(
            new VideoFrame(
                new CpuImage(PlaneLayout.Packed(PixelFormat.Bgra, size)),
                new VideoFormat(PixelFormat.Bgra, size.Width, size.Height),
                MediaTimestamp.Captured(MediaTime.Zero),
                pixels,
                VideoColor.Bt709
            )
        );

        TestSignalMeasurement measured = analyzer.Measure();
        Assert.AreEqual(1, measured.Frames, "the barcode is read from the green");
        Assert.AreEqual(kept ? 1 : 0, measured.WithAlpha);
        ((IDisposable)tap).Dispose();
    }

    private static VideoFrame Frame(PixelFormat format) =>
        new(
            new CpuImage(PlaneLayout.Packed(format, _size)),
            new VideoFormat(format, _size.Width, _size.Height),
            MediaTimestamp.Captured(MediaTime.Zero),
            new byte[PlaneLayout.PackedSize(format, _size)],
            VideoColor.Bt709
        );

    private sealed class RecordingSink : IVideoSink
    {
        private readonly List<PixelFormat> _received = [];

        public VideoConstraints Constraints { get; } =
            VideoConstraints.Cpu(PixelFormat.Bgra, PixelFormat.Nv12);

        public ImmutableArray<PixelFormat> Received => [.. _received];

        public void OnFrame(in VideoFrame frame) => _received.Add(frame.Format.PixelFormat);
    }

    // Reads any frame back as a blank NV12 picture in memory.
    private sealed class ReadBackFactory : IVideoProcessorFactory
    {
        public int Processed { get; private set; }

        public int Rank => 0;

        public VideoProcessorInfo? QueryCapabilities(
            VideoStreamDescription input,
            VideoProcessing processing
        ) =>
            new(
                "read-back",
                IsHardwareAccelerated: false,
                input with
                {
                    Storage = VideoStorageKind.Cpu,
                    PixelFormat = PixelFormat.Nv12,
                }
            );

        // ! The test fails here when there is none.
        public IVideoProcessor Create(VideoStreamDescription input, VideoProcessing processing) =>
            new Reader(this, QueryCapabilities(input, processing)!);

        private sealed class Reader(ReadBackFactory factory, VideoProcessorInfo info)
            : IVideoProcessor
        {
            public VideoProcessorInfo Info => info;

            public void Process(in VideoFrame frame, IVideoFrameConsumer consumer)
            {
                factory.Processed++;
                consumer.OnFrame(Frame(PixelFormat.Nv12));
            }

            public void Dispose() { }
        }
    }
}
