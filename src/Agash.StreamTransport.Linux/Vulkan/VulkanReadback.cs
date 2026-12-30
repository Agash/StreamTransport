using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// Reads pictures back into memory, through a buffer kept between them, so reading one allocates nothing once the
/// first of its size was read. One reader at a time.
/// </summary>
internal sealed class VulkanReadback : IDisposable
{
    private VulkanBuffer? _staging;
    private bool _disposed;

    /// <summary>
    /// Reads the visible part of a DMA-BUF picture: what a consumer reading memory is handed. Waits on the GPU for
    /// the picture's producer, and returns once the copy has run.
    /// </summary>
    /// <param name="engine">The GPU.</param>
    /// <param name="source">The picture.</param>
    /// <param name="format">Its format: BGRA, RGBA or NV12.</param>
    /// <param name="destination">
    /// Where the planes go, one after another, the chroma plane at the stride its width scales it to.
    /// </param>
    /// <param name="stride">Bytes per row of the first plane in <paramref name="destination"/>.</param>
    /// <exception cref="TimeoutException">The producer's GPU did not finish the picture.</exception>
    public void Read(
        VulkanEngine engine,
        in DmaBufImage source,
        VideoFormat format,
        Span<byte> destination,
        int stride
    )
    {
        VideoRect visible = format.VisibleRect;
        Span<PlaneCopy> room = stackalloc PlaneCopy[2];
        ReadOnlySpan<PlaneCopy> planes = Layout(format.PixelFormat, visible, stride, room);
        ArgumentOutOfRangeException.ThrowIfLessThan(
            destination.Length,
            planes[^1].Offset
                + (planes[^1].Stride * (planes[^1].Size.Height - 1))
                + planes[^1].RowBytes
        );
        using ImportCache.Lease import = engine.Imports.Import(
            in source,
            format.PixelFormat,
            format.CodedSize,
            VkImageUsageFlags.TransferSrc
        );
        if (TryReadInto(engine, source, import.Planes, planes, destination))
        {
            return;
        }

        Span<PlaneCopy> packedRoom = stackalloc PlaneCopy[2];
        ReadOnlySpan<PlaneCopy> packed = Layout(
            format.PixelFormat,
            visible,
            visible.Width * import.Planes[0].TexelBytes,
            packedRoom
        );
        ReadOnlySpan<byte> bytes = Stage(engine, source, import.Planes, packed);
        for (int plane = 0; plane < planes.Length; plane++)
        {
            (PlaneCopy from, PlaneCopy to) = (packed[plane], planes[plane]);
            for (int row = 0; row < to.Size.Height; row++)
            {
                bytes
                    .Slice(from.Offset + (row * from.Stride), from.RowBytes)
                    .CopyTo(destination[(to.Offset + (row * to.Stride))..]);
            }
        }
    }

    /// <summary>
    /// Reads a picture of this device back, its planes tightly packed one after another; the bytes stay valid until
    /// the next read.
    /// </summary>
    /// <param name="engine">The GPU.</param>
    /// <param name="picture">The picture.</param>
    /// <param name="format">Its format.</param>
    /// <param name="size">Its size.</param>
    /// <returns>The bytes.</returns>
    public ReadOnlySpan<byte> Read(
        VulkanEngine engine,
        PooledDmaBuf picture,
        PixelFormat format,
        VideoSize size
    )
    {
        Span<PlaneCopy> room = stackalloc PlaneCopy[2];
        int stride = size.Width * picture.Planes[0].TexelBytes;
        return Stage(
            engine,
            source: null,
            picture.Planes,
            Layout(format, VideoRect.Of(size), stride, room)
        );
    }

    /// <summary>Frees the buffer.</summary>
    public void Dispose()
    {
        _disposed = true;
        _staging?.Dispose();
        _staging = null;
    }

    // Straight into the destination where the GPU imports it.
    private static bool TryReadInto(
        VulkanEngine engine,
        in DmaBufImage source,
        VulkanImage[] images,
        ReadOnlySpan<PlaneCopy> planes,
        Span<byte> destination
    )
    {
        for (int i = 0; i < planes.Length; i++)
        {
            if (planes[i].Stride % images[i].TexelBytes != 0)
            {
                return false;
            }
        }

        // SAFETY: the memory is pinned until the import is disposed, which is after the copy has run; the caller
        // checked that the planes fit in it.
        unsafe
        {
            fixed (byte* target = destination)
            {
                if (
                    !HostImport.TryCreate(engine, target, destination.Length, out HostImport import)
                )
                {
                    return false;
                }

                using (import)
                {
                    Copy(engine, source, images, planes, import.Buffer);
                }

                return true;
            }
        }
    }

    private static void Copy(
        VulkanEngine engine,
        DmaBufImage? source,
        VulkanImage[] images,
        ReadOnlySpan<PlaneCopy> planes,
        VkBuffer destination
    )
    {
        using VulkanBatch batch = engine.Queue.Begin();
        if (source is { } producer)
        {
            batch.WaitFor(in producer);
        }

        batch.Acquire(images);
        for (int i = 0; i < planes.Length; i++)
        {
            batch.Copy(
                images[i],
                planes[i].Left,
                planes[i].Top,
                planes[i].Size,
                destination,
                planes[i].Offset,
                planes[i].Stride
            );
        }

        batch.Release(images);
        batch.SubmitAndWait();
    }

    // Where each plane's visible part goes in memory.
    private static ReadOnlySpan<PlaneCopy> Layout(
        PixelFormat format,
        VideoRect visible,
        int stride,
        Span<PlaneCopy> room
    )
    {
        VideoSize size = new(visible.Width, visible.Height);
        if (format != PixelFormat.Nv12)
        {
            room[0] = new PlaneCopy(visible.X, visible.Y, size, visible.Width * 4, 0, stride);
            return room[..1];
        }

        VideoSize chroma = new((size.Width + 1) / 2, (size.Height + 1) / 2);
        int rowBytes = chroma.Width * 2;
        room[0] = new PlaneCopy(visible.X, visible.Y, size, size.Width, 0, stride);
        room[1] = new PlaneCopy(
            visible.X / 2,
            visible.Y / 2,
            chroma,
            rowBytes,
            stride * size.Height,
            (int)((long)stride * rowBytes / size.Width)
        );
        return room[..2];
    }

    private ReadOnlySpan<byte> Stage(
        VulkanEngine engine,
        DmaBufImage? source,
        VulkanImage[] images,
        scoped ReadOnlySpan<PlaneCopy> planes
    )
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int size = planes[^1].Offset + (planes[^1].Stride * planes[^1].Size.Height);
        if (_staging is not { } staging || staging.Size < size || !staging.IsOn(engine))
        {
            _staging?.Dispose();
            _staging = null;
            _staging = staging = new VulkanBuffer(engine, size);
        }

        Copy(engine, source, images, planes, staging.Handle);
        return staging.Bytes()[..size];
    }

    // A plane's visible part, in texels, and where it goes, in bytes.
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PlaneCopy(
        int Left,
        int Top,
        VideoSize Size,
        int RowBytes,
        int Offset,
        int Stride
    );
}
