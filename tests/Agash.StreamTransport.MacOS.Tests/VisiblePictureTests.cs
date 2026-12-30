using Agash.StreamTransport.MacOS.Metal;
using Agash.StreamTransport.MacOS.Syphon;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Tests;

namespace Agash.StreamTransport.MacOS.Tests;

/// <summary>Metal and Syphon see the visible picture of a frame alone.</summary>
[TestClass]
public sealed class VisiblePictureTests(TestContext context)
{
    private static readonly MetalVideoProcessorFactory Factory = new();

    [TestMethod]
    [DataRow(PixelFormat.Bgra, PixelFormat.Nv12, false)]
    [DataRow(PixelFormat.Bgra, PixelFormat.Nv12, true)]
    [DataRow(PixelFormat.Bgra, PixelFormat.Bgra, true)]
    [DataRow(PixelFormat.Nv12, PixelFormat.Bgra, false)]
    [DataRow(PixelFormat.Nv12, PixelFormat.Bgra, true)]
    [DataRow(PixelFormat.Nv12, PixelFormat.Nv12, true)]
    public async Task Process_TakesThePictureAlone(
        PixelFormat from,
        PixelFormat to,
        bool fromMemory
    )
    {
        byte[][] expected = await ProcessAsync(PaddedPicture.Alone(from), to, fromMemory);
        byte[][] actual = await ProcessAsync(PaddedPicture.Around(from), to, fromMemory);

        PaddedPicture.AssertAlike(expected, actual);
    }

    [TestMethod]
    [DataRow(VideoStorageKind.IOSurface)]
    [DataRow(VideoStorageKind.Cpu)]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task SyphonSink_PublishesThePictureAlone(VideoStorageKind storage)
    {
        PaddedPicture around = PaddedPicture.Around(PixelFormat.Bgra);
        using SyphonVideoSink sink = new(
            $"StreamTransport test {Guid.NewGuid():N}",
            TestSurfaces.Device
        );
        using SyphonVideoSource source = new(sink.Description, TestSurfaces.Device);
        Reader reader = new();
        using IDisposable connection = source.Connect(reader, sink.Constraints);
        PooledSurface surface = Upload(around);
        try
        {
            using PeriodicTimer frames = new(TimeSpan.FromMilliseconds(10), TimeProvider.System);
            do
            {
                sink.OnFrame(
                    storage == VideoStorageKind.Cpu
                        ? around.InMemory()
                        : TestSurfaces.Frame(surface, around.Format, around.Color)
                );
            } while (
                !reader.Planes.IsCompleted
                && await frames.WaitForNextTickAsync(context.CancellationToken)
            );
        }
        finally
        {
            surface.Release();
        }

        PaddedPicture.AssertAlike(
            PaddedPicture.Alone(PixelFormat.Bgra).Planes,
            await reader.Planes
        );
    }

    // An upload keeps the range its frame is in, which VideoToolbox reads from the surface's format.
    [TestMethod]
    public async Task Upload_FullRangeNv12_StaysFullRange()
    {
        PaddedPicture picture = PaddedPicture.Alone(PixelFormat.Nv12);
        using IVideoProcessor processor = Create(picture, PixelFormat.Nv12, fromMemory: true);
        VideoFrame memory = picture.InMemory();
        VideoColor full = VideoColor.Bt709 with { Range = ColorRange.Full };
        VideoFrame frame = new(
            memory.Storage,
            memory.Format,
            memory.Timestamp,
            picture.Planes.SelectMany(static p => p).ToArray(),
            color: full
        );
        Reader reader = new();

        processor.Process(in frame, reader);

        _ = await reader.Planes.WaitAsync(context.CancellationToken);
        Assert.AreEqual(full, reader.Color);
        Assert.AreEqual(
            (uint)CoreVideo.CVPixelFormatType.CV420YpCbCr8BiPlanarFullRange,
            reader.SurfaceFormat
        );
    }

    // Alpha from memory is packed on the GPU as it is from a surface.
    [TestMethod]
    [DataRow(AlphaLayout.PackSideBySide)]
    [DataRow(AlphaLayout.PackStacked)]
    public async Task Process_PacksAlphaFromMemory(AlphaLayout layout)
    {
        PaddedPicture picture = PaddedPicture.Around(PixelFormat.Bgra);
        byte[][] expected = await ProcessAsync(picture, PixelFormat.Nv12, false, layout);
        byte[][] actual = await ProcessAsync(picture, PixelFormat.Nv12, true, layout);

        PaddedPicture.AssertAlike(expected, actual);
    }

    private static IVideoProcessor Create(
        PaddedPicture picture,
        PixelFormat to,
        bool fromMemory,
        AlphaLayout alpha = AlphaLayout.None
    ) =>
        Factory.Create(
            new VideoStreamDescription(
                fromMemory ? VideoStorageKind.Cpu : VideoStorageKind.IOSurface,
                picture.Format.PixelFormat,
                PaddedPicture.Size,
                fromMemory ? null : TestSurfaces.Device
            ),
            new VideoProcessing(
                new VideoConstraints([VideoStorageKind.IOSurface], [to], TestSurfaces.Device),
                Alpha: alpha
            )
        );

    private static PooledSurface Upload(PaddedPicture picture) =>
        TestSurfaces.Upload(
            picture.Format.PixelFormat,
            picture.Format.CodedSize.Width,
            picture.Format.CodedSize.Height,
            picture.Planes
        );

    private async Task<byte[][]> ProcessAsync(
        PaddedPicture picture,
        PixelFormat to,
        bool fromMemory,
        AlphaLayout alpha = AlphaLayout.None
    )
    {
        using IVideoProcessor processor = Create(picture, to, fromMemory, alpha);
        Reader reader = new();
        if (fromMemory)
        {
            processor.Process(picture.InMemory(), reader);
        }
        else
        {
            PooledSurface surface = Upload(picture);
            processor.Process(TestSurfaces.Frame(surface, picture.Format, picture.Color), reader);
            surface.Release();
        }

        return await reader.Planes.WaitAsync(context.CancellationToken);
    }

    // Reads the first frame it is handed.
    private sealed class Reader : IVideoFrameConsumer
    {
        private readonly TaskCompletionSource<byte[][]> _planes = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public Task<byte[][]> Planes => _planes.Task;

        public VideoColor Color { get; private set; }

        public uint SurfaceFormat { get; private set; }

        public void OnFrame(in VideoFrame frame)
        {
            if (_planes.Task.IsCompleted)
            {
                return;
            }

            Assert.IsTrue(frame.Storage.TryGetValue(out IOSurfaceImage image));
            Color = frame.Color;
            SurfaceFormat = ObjCRuntime
                .Runtime.GetINativeObject<IOSurface.IOSurface>(image.Surface, false)!
                .PixelFormat;
            _planes.TrySetResult(TestSurfaces.Download(image, frame.Format));
        }
    }
}
