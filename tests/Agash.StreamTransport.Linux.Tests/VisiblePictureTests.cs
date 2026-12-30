using Agash.StreamTransport.Linux.PipeWire;
using Agash.StreamTransport.Linux.Vulkan;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Tests;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Tests;

/// <summary>Each Vulkan path sees the visible picture of a frame alone.</summary>
[TestClass]
[OSCondition(OperatingSystems.Linux)]
public sealed class VisiblePictureTests
{
    private static readonly VulkanVideoProcessorFactory Factory = new();

    [TestMethod]
    [DataRow(PixelFormat.Bgra, PixelFormat.Nv12, false)]
    [DataRow(PixelFormat.Bgra, PixelFormat.Nv12, true)]
    [DataRow(PixelFormat.Nv12, PixelFormat.Bgra, false)]
    public void Process_ConvertsThePictureAlone(PixelFormat from, PixelFormat to, bool fromMemory)
    {
        byte[][] expected = Convert(PaddedPicture.Alone(from), from, to, fromMemory);
        byte[][] actual = Convert(PaddedPicture.Around(from), from, to, fromMemory);

        PaddedPicture.AssertAlike(expected, actual);
    }

    [TestMethod]
    [DataRow(PixelFormat.Bgra)]
    [DataRow(PixelFormat.Nv12)]
    public void Readback_ReadsThePictureAlone(PixelFormat format)
    {
        PaddedPicture around = PaddedPicture.Around(format);
        PooledDmaBuf surface = Upload(around);
        try
        {
            byte[][] read = TestDmaBufs.Download(
                surface.Describe(TestDmaBufs.Engine.Identity),
                around.Format
            );

            PaddedPicture.AssertAlike(PaddedPicture.Alone(format).Planes, read);
        }
        finally
        {
            surface.Release();
        }
    }

    [TestMethod]
    [DataRow(PixelFormat.Bgra)]
    [DataRow(PixelFormat.Nv12)]
    public void SharedPicturesCopy_CopiesThePictureAlone(PixelFormat format)
    {
        PaddedPicture around = PaddedPicture.Around(format);
        PooledDmaBuf surface = Upload(around);
        VulkanImage[] shared = VulkanPictures.Export(
            TestDmaBufs.Engine,
            PicturePlane.Of(format, PaddedPicture.Size),
            VkImageUsageFlags.TransferDst | VkImageUsageFlags.TransferSrc
        );
        try
        {
            SharedPictures.Copy(
                TestDmaBufs.Engine,
                TestDmaBufs.Frame(surface, around.Format),
                shared,
                ready: null
            );

            DmaBufImage image = VulkanPictures.Describe(
                shared,
                format,
                TestDmaBufs.Engine.Identity
            );
            PaddedPicture.AssertAlike(
                PaddedPicture.Alone(format).Planes,
                TestDmaBufs.Download(
                    image,
                    new VideoFormat(format, PaddedPicture.Size.Width, PaddedPicture.Size.Height)
                )
            );
        }
        finally
        {
            foreach (VulkanImage plane in shared)
            {
                plane.Dispose();
            }

            surface.Release();
        }
    }

    private static byte[][] Convert(
        PaddedPicture picture,
        PixelFormat from,
        PixelFormat to,
        bool fromMemory
    )
    {
        VulkanEngine engine = TestDmaBufs.Engine;
        using IVideoProcessor processor = Factory.Create(
            new VideoStreamDescription(
                fromMemory ? VideoStorageKind.Cpu : VideoStorageKind.DmaBuf,
                from,
                PaddedPicture.Size,
                fromMemory ? null : engine.Identity
            ),
            new VideoProcessing(
                new VideoConstraints([VideoStorageKind.DmaBuf], [to], engine.Identity)
            )
        );
        Reader reader = new();
        if (fromMemory)
        {
            VideoFrame frame = picture.InMemory();
            processor.Process(in frame, reader);
            return reader.Planes;
        }

        PooledDmaBuf surface = Upload(picture);
        try
        {
            processor.Process(TestDmaBufs.Frame(surface, picture.Format, picture.Color), reader);
            return reader.Planes;
        }
        finally
        {
            surface.Release();
        }
    }

    private static PooledDmaBuf Upload(PaddedPicture picture) =>
        TestDmaBufs.Upload(
            picture.Format.PixelFormat,
            picture.Format.CodedSize.Width,
            picture.Format.CodedSize.Height,
            picture.Planes
        );

    private sealed class Reader : IVideoFrameConsumer
    {
        public byte[][] Planes { get; private set; } = [];

        public void OnFrame(in VideoFrame frame)
        {
            Assert.IsTrue(frame.Storage.TryGetValue(out DmaBufImage image));
            Planes = TestDmaBufs.Download(image, frame.Format);
        }
    }
}
