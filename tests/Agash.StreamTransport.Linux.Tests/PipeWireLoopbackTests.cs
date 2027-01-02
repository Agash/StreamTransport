using System.Globalization;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Linux.PipeWire;
using Agash.StreamTransport.Linux.Vulkan;
using Agash.StreamTransport.Media;
using PipeWire.NET;
using PipeWire.NET.Graph;
using PixelFormat = Agash.StreamTransport.Media.PixelFormat;

namespace Agash.StreamTransport.Linux.Tests;

// Sinks published into the running PipeWire daemon and read back by sources that target them.
[TestClass]
[OSCondition(OperatingSystems.Linux)]
public sealed class PipeWireLoopbackTests
{
    private const int Width = 64;
    private const int Height = 32;

    public TestContext TestContext { get; set; }

    [TestMethod]
    [TestCategory("Integration")]
    [Timeout(30_000, CooperativeCancellation = true)]
    [DataRow(PixelFormat.Bgra)]
    [DataRow(PixelFormat.Nv12)]
    public async Task VideoSinkToSource_CarriesThePicture(PixelFormat format)
    {
        await using PipeWireContext context = await StartAsync();
        byte[] pixels = new byte[PlaneLayout.PackedSize(format, new VideoSize(Width, Height))];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)(i * 7 % 251);
        }

        using PipeWireVideoSink sink = new(
            context,
            $"streamtransport-test-{Guid.NewGuid():N}",
            new PipeWireVideoSinkOptions { AutoConnect = false }
        );
        Publish(sink, format, pixels);
        uint node = await sink.WaitForNodeIdAsync(TestContext.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, TestContext.CancellationToken);

        using PipeWireVideoSource source = new(
            context,
            new PipeWireVideoSourceOptions
            {
                TargetNodeId = node,
                PreferredSize = new VideoSize(Width, Height),
            }
        );
        Keeper keeper = new();
        using IDisposable connection = source.Connect(keeper, VideoConstraints.Cpu(format));
        using (PeriodicTimer frames = new(TimeSpan.FromMilliseconds(20), TimeProvider.System))
        using (CancellationTokenSource expiry = new(TimeSpan.FromSeconds(15), TimeProvider.System))
        {
            while (!keeper.Kept.IsCompleted && await frames.WaitForNextTickAsync(expiry.Token))
            {
                Publish(sink, format, pixels);
            }
        }

        using VideoFrameLease kept = await keeper.Kept;
        Assert.AreEqual(new VideoFormat(format, Width, Height), kept.Frame.Format);
        Assert.AreSequenceEqual(pixels, Packed(kept.Frame, format));
        Assert.IsNotNull(sink.OutputLatency, "a running sink knows its delay to the consumer");
        Assert.IsLessThan(TimeSpan.FromSeconds(1), sink.OutputLatency.Value);
    }

    [TestMethod]
    [TestCategory("Integration")]
    [Timeout(30_000, CooperativeCancellation = true)]
    [DataRow(PixelFormat.Bgra)]
    [DataRow(PixelFormat.Nv12)]
    public async Task GpuVideoSinkToSource_StaysOnTheGpu(PixelFormat format)
    {
        await using PipeWireContext context = await StartAsync();
        bool nv12 = format == PixelFormat.Nv12;
        byte[][] planes = nv12
            ? [new byte[Width * Height], new byte[Width * Height / 2]]
            : [new byte[Width * Height * 4]];
        foreach (byte[] plane in planes)
        {
            for (int i = 0; i < plane.Length; i++)
            {
                plane[i] = (byte)(i * 7 % 251);
            }
        }

        VideoColor color = nv12 ? VideoColor.Bt709 : VideoColor.Srgb;
        PooledDmaBuf picture = TestDmaBufs.Upload(format, Width, Height, planes);
        try
        {
            using PipeWireVideoSink sink = new(
                context,
                $"streamtransport-gpu-test-{Guid.NewGuid():N}"
            );
            sink.OnFrame(TestDmaBufs.Frame(picture, format, Width, Height, color));
            uint node = await sink.WaitForNodeIdAsync(TestContext.CancellationToken)
                .WaitAsync(
                    TimeSpan.FromSeconds(5),
                    TimeProvider.System,
                    TestContext.CancellationToken
                );

            using PipeWireVideoSource source = new(
                context,
                new PipeWireVideoSourceOptions
                {
                    TargetNodeId = node,
                    PreferredSize = new VideoSize(Width, Height),
                }
            );
            Keeper keeper = new();
            using IDisposable connection = source.Connect(
                keeper,
                new VideoConstraints([VideoStorageKind.DmaBuf], [format])
            );
            using (PeriodicTimer frames = new(TimeSpan.FromMilliseconds(20), TimeProvider.System))
            using (
                CancellationTokenSource expiry = new(TimeSpan.FromSeconds(15), TimeProvider.System)
            )
            {
                while (!keeper.Kept.IsCompleted && await frames.WaitForNextTickAsync(expiry.Token))
                {
                    sink.OnFrame(TestDmaBufs.Frame(picture, format, Width, Height, color));
                }
            }

            using VideoFrameLease kept = await keeper.Kept;
            Assert.IsTrue(
                kept.Frame.Storage.TryGetValue(out DmaBufImage image),
                $"the frame crossed on the GPU; it arrived as {kept.Frame.Storage.Kind}"
            );
            Assert.AreEqual(format, kept.Frame.Format.PixelFormat);
            byte[][] read = TestDmaBufs.Download(image, format, Width, Height);
            for (int plane = 0; plane < planes.Length; plane++)
            {
                Assert.AreSequenceEqual(
                    planes[plane],
                    read[plane],
                    string.Create(CultureInfo.InvariantCulture, $"plane {plane}")
                );
            }
        }
        finally
        {
            picture.Release();
        }
    }

    // The sink lends the shared buffer the consumer takes next and the processor draws the frame
    // straight into it: what the consumer gets was never copied into the sink.
    [TestMethod]
    [TestCategory("Integration")]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task ProcessorToGpuVideoSink_DrawsIntoTheSharedBuffer()
    {
        await using PipeWireContext context = await StartAsync();
        byte[] luma = [.. Enumerable.Repeat((byte)128, Width * Height)];
        byte[] chroma = [.. Enumerable.Repeat((byte)128, Width * Height / 2)];
        PooledDmaBuf picture = TestDmaBufs.Upload(PixelFormat.Nv12, Width, Height, [luma, chroma]);
        try
        {
            using PipeWireVideoSink sink = new(
                context,
                $"streamtransport-draw-test-{Guid.NewGuid():N}"
            );
            using IVideoProcessor processor = new VulkanVideoProcessorFactory().Create(
                new VideoStreamDescription(
                    VideoStorageKind.DmaBuf,
                    PixelFormat.Nv12,
                    new VideoSize(Width, Height),
                    TestDmaBufs.Engine.Identity
                ),
                new VideoProcessing(sink.Constraints with { PixelFormats = [PixelFormat.Bgra] })
            );
            Assert.AreEqual(PixelFormat.Bgra, processor.Info.Output.PixelFormat);
            VideoFormat drawn = new(PixelFormat.Bgra, Width, Height);

            // The first frame makes the node; until a consumer settles on shared buffers there is
            // nothing to draw into.
            processor.Process(
                TestDmaBufs.Frame(picture, PixelFormat.Nv12, Width, Height, VideoColor.Bt709),
                sink
            );
            uint node = await sink.WaitForNodeIdAsync(TestContext.CancellationToken)
                .WaitAsync(
                    TimeSpan.FromSeconds(5),
                    TimeProvider.System,
                    TestContext.CancellationToken
                );
            using PipeWireVideoSource source = new(
                context,
                new PipeWireVideoSourceOptions
                {
                    TargetNodeId = node,
                    PreferredSize = new VideoSize(Width, Height),
                }
            );
            Keeper keeper = new(afterDrawing: true);
            using IDisposable connection = source.Connect(
                keeper,
                new VideoConstraints([VideoStorageKind.DmaBuf], [PixelFormat.Bgra])
            );
            using (PeriodicTimer frames = new(TimeSpan.FromMilliseconds(20), TimeProvider.System))
            using (
                CancellationTokenSource expiry = new(TimeSpan.FromSeconds(15), TimeProvider.System)
            )
            {
                while (!keeper.Kept.IsCompleted && await frames.WaitForNextTickAsync(expiry.Token))
                {
                    keeper.Drawn |=
                        sink.Render(
                            drawn,
                            new Drawing(
                                processor,
                                TestDmaBufs.Frame(
                                    picture,
                                    PixelFormat.Nv12,
                                    Width,
                                    Height,
                                    VideoColor.Bt709
                                )
                            ),
                            static (in target, scoped in drawing) =>
                                drawing.Processor.TryProcess(in drawing.Frame, in target)
                        ) == VideoRenderResult.Rendered;
                }
            }

            using VideoFrameLease kept = await keeper.Kept;
            Assert.IsTrue(kept.Frame.Storage.TryGetValue(out DmaBufImage image));
            Assert.AreSequenceEqual(
                new byte[] { 130, 130, 130, 255 },
                TestDmaBufs.Download(image, PixelFormat.Bgra, Width, Height)[0][..4]
            );
        }
        finally
        {
            picture.Release();
        }
    }

    [TestMethod]
    [TestCategory("Integration")]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task GpuVideoSinkToMemorySource_IsReadBack()
    {
        await using PipeWireContext context = await StartAsync();
        byte[] pixels = new byte[Width * Height * 4];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)(i * 5 % 253);
        }

        PooledDmaBuf picture = TestDmaBufs.Upload(PixelFormat.Bgra, Width, Height, pixels);
        try
        {
            using PipeWireVideoSink sink = new(
                context,
                $"streamtransport-readback-{Guid.NewGuid():N}"
            );
            sink.OnFrame(
                TestDmaBufs.Frame(picture, PixelFormat.Bgra, Width, Height, VideoColor.Srgb)
            );
            uint node = await sink.WaitForNodeIdAsync(TestContext.CancellationToken)
                .WaitAsync(
                    TimeSpan.FromSeconds(5),
                    TimeProvider.System,
                    TestContext.CancellationToken
                );

            using PipeWireVideoSource source = new(
                context,
                new PipeWireVideoSourceOptions
                {
                    TargetNodeId = node,
                    PreferredSize = new VideoSize(Width, Height),
                }
            );
            Keeper keeper = new();
            using IDisposable connection = source.Connect(
                keeper,
                VideoConstraints.Cpu(PixelFormat.Bgra)
            );
            using (PeriodicTimer frames = new(TimeSpan.FromMilliseconds(20), TimeProvider.System))
            using (
                CancellationTokenSource expiry = new(TimeSpan.FromSeconds(15), TimeProvider.System)
            )
            {
                while (!keeper.Kept.IsCompleted && await frames.WaitForNextTickAsync(expiry.Token))
                {
                    sink.OnFrame(
                        TestDmaBufs.Frame(picture, PixelFormat.Bgra, Width, Height, VideoColor.Srgb)
                    );
                }
            }

            using VideoFrameLease kept = await keeper.Kept;
            Assert.AreEqual(
                VideoStorageKind.Cpu,
                kept.Frame.Storage.Kind,
                "the consumer took memory"
            );
            Assert.AreSequenceEqual(pixels, Packed(kept.Frame, PixelFormat.Bgra));
        }
        finally
        {
            picture.Release();
        }
    }

    [TestMethod]
    [TestCategory("Integration")]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task AudioSinkToSource_CarriesTheToneWithCaptureTimes()
    {
        await using PipeWireContext context = await StartAsync();
        using PipeWireAudioSink sink = new(
            context,
            new PipeWireAudioOptions
            {
                AutoConnect = false,
                NodeName = $"streamtransport-test-{Guid.NewGuid():N}",
            }
        );
        uint node = await sink.WaitForNodeIdAsync(TestContext.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, TestContext.CancellationToken);
        using PipeWireAudioSource source = new(
            context,
            new PipeWireAudioOptions { TargetNodeId = node }
        );
        Heard heard = new(samples: 48_000 / 4);
        using IDisposable connection = source.Connect(heard);

        using (PeriodicTimer period = new(TimeSpan.FromMilliseconds(10), TimeProvider.System))
        using (CancellationTokenSource expiry = new(TimeSpan.FromSeconds(15), TimeProvider.System))
        {
            for (
                int chunk = 0;
                !heard.Done.IsCompleted && await period.WaitForNextTickAsync(expiry.Token);
                chunk++
            )
            {
                sink.OnFrame(Tone(chunk));
            }
        }

        await heard.Done;
        Assert.IsGreaterThan(0.1, heard.Rms, "the tone came back");
        Assert.IsNotNull(sink.OutputLatency, "a running sink knows its latency");
        Assert.IsLessThan(TimeSpan.FromSeconds(1), sink.OutputLatency.Value);
        Assert.AreEqual(TimestampKind.Capture, heard.Kind);
        Assert.IsTrue(heard.Rising, "capture times rise");
        TimeSpan offset = MediaClock.System.Now - heard.Last;
        Assert.IsLessThan(
            TimeSpan.FromSeconds(1),
            offset.Duration(),
            $"The last capture is {offset} from now."
        );
    }

    [TestMethod]
    [TestCategory("Integration")]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task Microphone_RecordedAsAnySource_CarriesTheToneUntilItCloses()
    {
        string name = $"streamtransport-test-{Guid.NewGuid():N}";
        await using PipeWireContext context = await StartAsync();
        await using PipeWireRegistry registry = new(context);
        PipeWireAudioOptions options = new() { NodeName = name, Microphone = true };
        using (PipeWireAudioSink sink = new(context, options))
        {
            uint node = await sink.WaitForNodeIdAsync(TestContext.CancellationToken);
            PipeWireGraphSnapshot graph = await registry.WaitUntilAsync(
                current => current.Nodes.Any(n => n.Id == node),
                TestContext.CancellationToken
            );
            Assert.AreEqual("Audio/Source", graph.Nodes.Single(n => n.Id == node).MediaClass);

            using PipeWireAudioSource source = new(
                context,
                new PipeWireAudioOptions { TargetObject = name }
            );
            Heard heard = new(samples: 48_000 / 4);
            using IDisposable connection = source.Connect(heard);
            using PeriodicTimer period = new(TimeSpan.FromMilliseconds(10), TimeProvider.System);
            for (
                int chunk = 0;
                !heard.Done.IsCompleted
                    && await period.WaitForNextTickAsync(TestContext.CancellationToken);
                chunk++
            )
            {
                sink.OnFrame(Tone(chunk));
            }

            Assert.IsGreaterThan(0.1, heard.Rms, "the tone came back");
        }

        _ = await registry.WaitUntilAsync(
            current => current.Nodes.All(n => n.Name != name),
            TestContext.CancellationToken
        );
    }

    private static async Task<PipeWireContext> StartAsync()
    {
        PipeWireContext context = new();
        try
        {
            await context.StartAsync();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await context.DisposeAsync();
            Assert.Inconclusive($"No PipeWire daemon: {exception.Message}");
        }

        return context;
    }

    private static void Publish(PipeWireVideoSink sink, PixelFormat format, byte[] pixels) =>
        sink.OnFrame(
            new VideoFrame(
                new VideoStorage(
                    new CpuImage(PlaneLayout.Packed(format, new VideoSize(Width, Height)))
                ),
                new VideoFormat(format, Width, Height),
                MediaTimestamp.Captured(MediaClock.System.Now),
                pixels
            )
        );

    // A frame's planes, rows packed tightly, as they were published.
    private static byte[] Packed(VideoFrame frame, PixelFormat format)
    {
        var packed = PlaneLayout.Packed(format, new VideoSize(Width, Height));
        byte[] bytes = new byte[PlaneLayout.PackedSize(format, new VideoSize(Width, Height))];
        Assert.IsTrue(frame.Storage.TryGetValue(out CpuImage image));
        for (int plane = 0; plane < packed.Count; plane++)
        {
            int stride = image.Planes[plane].Stride;
            int rowBytes = packed[plane].Stride;
            for (int row = 0; row < PlaneLayout.PlaneRows(format, plane, Height); row++)
            {
                frame
                    .GetPlane(plane)
                    .Slice(row * stride, rowBytes)
                    .CopyTo(bytes.AsSpan(packed[plane].Offset + (row * rowBytes)));
            }
        }

        return bytes;
    }

    private static AudioFrame Tone(int chunk)
    {
        float[] samples = new float[480 * 2];
        for (int s = 0; s < 480; s++)
        {
            float value = 0.25f * MathF.Sin(2 * MathF.PI * 1000 * ((chunk * 480) + s) / 48_000f);
            samples[s * 2] = value;
            samples[(s * 2) + 1] = value;
        }

        return new AudioFrame(
            unsafe(MemoryMarshal.AsBytes(samples.AsSpan())),
            PipeWireAudioSource.Transport,
            MediaTimestamp.Captured(MediaClock.System.Now)
        );
    }

    // A frame and the processor that draws it into the sink's buffer.
    private readonly ref struct Drawing(IVideoProcessor processor, VideoFrame frame)
    {
        public readonly IVideoProcessor Processor = processor;

        public readonly VideoFrame Frame = frame;
    }

    // Keeps the first frame it is handed, or the first once a frame has been drawn into the sink.
    private sealed class Keeper(bool afterDrawing = false) : IVideoFrameConsumer
    {
        private readonly TaskCompletionSource<VideoFrameLease> _kept = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private volatile bool _drawn;

        public bool Drawn
        {
            get => _drawn;
            set => _drawn = value;
        }

        public Task<VideoFrameLease> Kept => _kept.Task;

        public void OnFrame(in VideoFrame frame)
        {
            if (!_kept.Task.IsCompleted && (!afterDrawing || _drawn))
            {
                VideoFrameLease lease = frame.Retain();
                if (!_kept.TrySetResult(lease))
                {
                    lease.Dispose();
                }
            }
        }
    }

    // Measures what it hears once the tone arrives.
    private sealed class Heard(int samples) : IAudioFrameConsumer
    {
        private readonly TaskCompletionSource _done = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private double _sum;
        private int _count;

        public Task Done => _done.Task;

        public double Rms { get; private set; }

        public TimestampKind Kind { get; private set; }

        public bool Rising { get; private set; } = true;

        public MediaTime Last { get; private set; }

        public void OnFrame(in AudioFrame frame)
        {
            Kind = frame.Timestamp.Kind;
            Rising &= frame.Timestamp.Time > Last;
            Last = frame.Timestamp.Time;
            foreach (float value in frame.Floats)
            {
                if (value != 0 || _count > 0)
                {
                    _sum += value * value;
                    _count++;
                }
            }

            if (_count >= samples * 2)
            {
                Rms = Math.Sqrt(_sum / _count);
                _done.TrySetResult();
            }
        }
    }
}
