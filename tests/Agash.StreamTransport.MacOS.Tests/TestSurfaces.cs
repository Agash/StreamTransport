using Agash.StreamTransport.MacOS.Metal;
using Agash.StreamTransport.Media;
using ObjCRuntime;

namespace Agash.StreamTransport.MacOS.Tests;

// IOSurfaces written and read on the CPU.
internal static class TestSurfaces
{
    public static GpuIdentity Device { get; } = MetalEngine.For(null).Identity;

    // A pooled surface holding the planes, tightly packed rows each; the pool goes with the surface.
    public static PooledSurface Upload(
        PixelFormat format,
        int width,
        int height,
        params byte[][] planes
    )
    {
        VideoSize size = new(width, height);
        using IOSurfacePool pool = new(format, size);
        PooledSurface surface = pool.Rent();
        VideoFrame frame = new(
            new CpuImage(PlaneLayout.Packed(format, size)),
            new VideoFormat(format, width, height),
            MediaTimestamp.Captured(default),
            planes.SelectMany(static p => p).ToArray()
        );
        using SurfaceMemory memory = new(surface.Surface, format, write: true);
        frame.CopyVisibleTo(memory.Bytes, memory.Layout);
        return surface;
    }

    // The visible picture's planes, tightly packed rows each.
    public static byte[][] Download(IOSurfaceImage image, VideoFormat format)
    {
        IOSurface.IOSurface surface = Runtime.GetINativeObject<IOSurface.IOSurface>(
            image.Surface,
            false
        )!;
        using SurfaceMemory memory = new(surface, format.PixelFormat);
        VideoFrame frame = new(
            new CpuImage(memory.Layout),
            format,
            MediaTimestamp.Captured(default),
            memory.Bytes
        );
        VideoSize size = new(format.VisibleRect.Width, format.VisibleRect.Height);
        var layout = PlaneLayout.Packed(format.PixelFormat, size);
        byte[] all = new byte[size.Width * size.Height * 4];
        frame.CopyVisibleTo(all, in layout);
        byte[][] planes = new byte[layout.Count][];
        for (int plane = 0; plane < planes.Length; plane++)
        {
            int rows = PlaneLayout.PlaneRows(format.PixelFormat, plane, size.Height);
            planes[plane] = all.AsSpan(layout[plane].Offset, layout[plane].Stride * rows).ToArray();
        }

        return planes;
    }

    public static byte[][] Download(
        IOSurfaceImage image,
        PixelFormat format,
        int width,
        int height
    ) => Download(image, new VideoFormat(format, width, height));

    public static VideoFrame Frame(
        PooledSurface surface,
        PixelFormat format,
        int width,
        int height,
        VideoColor color = default
    ) => Frame(surface, new VideoFormat(format, width, height), color);

    public static VideoFrame Frame(PooledSurface surface, VideoFormat format, VideoColor color) =>
        new(
            // SAFETY: a test releases its surface once it is done with the frame.
            new VideoStorage(unsafe(new IOSurfaceImage(surface.Handle, Device))),
            format,
            MediaTimestamp.Captured(new MediaTime(42)),
            color: color,
            retainer: new Held(surface)
        );

    // A test surface kept by holding it again.
    private sealed class Held(PooledSurface surface) : IVideoFrameRetainer
    {
        public VideoFrameLease Retain(in VideoFrame frame)
        {
            surface.Hold();
            return new IOSurfaceFrameLease(in frame, surface);
        }
    }
}
