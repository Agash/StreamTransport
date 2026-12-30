using Agash.StreamTransport.Linux.Vulkan;
using Agash.StreamTransport.Media;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Tests;

// DMA-BUFs written and read through the GPU's staging copies, row by row; downloads import the
// frame's planes the way a consumer on another device would.
internal static class TestDmaBufs
{
    // The machine's Vulkan GPU; a test that needs one is inconclusive where there is none (a CI runner).
    private static readonly Lazy<(VulkanEngine? Engine, string? Missing)> _engine = new(Create);

    public static VulkanEngine Engine =>
        _engine.Value.Engine
        ?? throw new AssertInconclusiveException(_engine.Value.Missing ?? "No Vulkan GPU.");

    // A pooled picture holding the planes, tightly packed rows each; the pool goes with the picture.
    public static PooledDmaBuf Upload(
        PixelFormat format,
        int width,
        int height,
        params byte[][] planes
    )
    {
        using DmaBufPool pool = new(Engine, format, new VideoSize(width, height));
        PooledDmaBuf picture = pool.Rent();
        for (int plane = 0; plane < planes.Length; plane++)
        {
            using VulkanBuffer staging = new(Engine, planes[plane].Length);
            planes[plane].CopyTo(staging.Bytes());
            using VulkanBatch batch = Engine.Queue.Begin();
            batch.Acquire(picture.Planes[plane]);
            batch.Copy(staging, picture.Planes[plane]);
            batch.Release(picture.Planes[plane]);
            batch.SubmitAndWait();
        }

        return picture;
    }

    // Read once the picture's producer has written it, as any reader on the CPU waits, split per plane.
    public static byte[][] Download(DmaBufImage image, PixelFormat format, int width, int height) =>
        Download(image, new VideoFormat(format, width, height));

    // The visible picture, split per plane.
    public static byte[][] Download(DmaBufImage image, VideoFormat format)
    {
        VideoSize size = new(format.VisibleRect.Width, format.VisibleRect.Height);
        int luma = size.Width * TexelBytes(format.PixelFormat, 0) * size.Height;
        byte[] packed = new byte[PlaneLayout.PackedSize(format.PixelFormat, size)];
        using VulkanReadback readback = new();
        readback.Read(
            Engine,
            in image,
            format,
            packed,
            size.Width * TexelBytes(format.PixelFormat, 0)
        );
        return format.PixelFormat == PixelFormat.Nv12 ? [packed[..luma], packed[luma..]] : [packed];
    }

    public static VideoFrame Frame(
        PooledDmaBuf picture,
        PixelFormat format,
        int width,
        int height,
        VideoColor color = default
    ) => Frame(picture, new VideoFormat(format, width, height), color);

    public static VideoFrame Frame(
        PooledDmaBuf picture,
        VideoFormat format,
        VideoColor color = default
    ) =>
        new(
            new VideoStorage(picture.Describe(Engine.Identity)),
            format,
            MediaTimestamp.Captured(new MediaTime(42)),
            color: color,
            retainer: new Held(picture)
        );

    private static (VulkanEngine? Engine, string? Refusal) Create()
    {
        try
        {
            return (VulkanEngine.For(device: null), null);
        }
        catch (Exception exception) when (exception is VkException or InvalidOperationException)
        {
            return (null, $"No Vulkan GPU that shares DMA-BUFs: {exception.Message}");
        }
    }

    private static int TexelBytes(PixelFormat format, int plane) =>
        format == PixelFormat.Nv12 ? plane + 1 : 4;

    // A test picture kept by holding it again.
    private sealed class Held(PooledDmaBuf picture) : IVideoFrameRetainer
    {
        public VideoFrameLease Retain(in VideoFrame frame)
        {
            picture.Hold();
            return DmaBufFrameLease.Of(in frame, picture);
        }
    }
}
