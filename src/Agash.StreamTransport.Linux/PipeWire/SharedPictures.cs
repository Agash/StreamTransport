using Agash.StreamTransport.Linux.Vulkan;
using Agash.StreamTransport.Media;
using PipeWire.NET.Media;
using Vortice.Vulkan;
using PipeWirePlane = PipeWire.NET.Media.VideoPlane;
using VideoFormat = Agash.StreamTransport.Media.VideoFormat;
using VideoFrame = Agash.StreamTransport.Media.VideoFrame;

namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>
/// The pictures behind a node's shared buffers, which its consumer reads. PipeWire asks for them and gives them back on
/// its loop's thread; the lock here is taken after every other and is never held while waiting for that thread.
/// </summary>
/// <param name="engine">The GPU they are on.</param>
internal sealed class SharedPictures(VulkanEngine engine) : IDmaBufAllocator, IDisposable
{
    private readonly Lock _gate = new();
    private readonly Dictionary<int, VulkanImage[]> _pictures = [];

    /// <summary>
    /// Copies the visible picture of a frame into a buffer's, on the GPU. With a point to signal, the reader waits
    /// for the copy on its GPU and nothing waits here, so the frame is kept until the copy has run; without one the
    /// copy is done when this returns.
    /// </summary>
    /// <param name="engine">The GPU.</param>
    /// <param name="frame">A frame on a DMA-BUF.</param>
    /// <param name="into">The planes of a picture of the frame's format and visible size.</param>
    /// <param name="ready">The point signalled once the copy is done.</param>
    public static void Copy(
        VulkanEngine engine,
        in VideoFrame frame,
        VulkanImage[] into,
        DrmSyncTimeline? ready
    )
    {
        VideoFormat format = frame.Format;
        _ = frame.Storage.TryGetValue(out DmaBufImage image);
        ImportCache.Lease source = engine.Imports.Import(
            in image,
            format.PixelFormat,
            format.CodedSize,
            VkImageUsageFlags.TransferSrc
        );
        using VulkanBatch batch = engine.Queue.BeginWith(source);
        batch.WaitFor(in image);
        batch.Acquire(source.Planes);
        batch.Acquire(into);
        for (int plane = 0; plane < into.Length; plane++)
        {
            bool chroma = PlaneLayout.IsChroma(format.PixelFormat, plane);
            batch.Copy(
                source.Planes[plane],
                chroma ? format.VisibleRect.X / 2 : format.VisibleRect.X,
                chroma ? format.VisibleRect.Y / 2 : format.VisibleRect.Y,
                into[plane]
            );
        }

        batch.Release(source.Planes);
        batch.Release(into);
        if (ready is { } signalled)
        {
            batch.Then(frame.Retain());
            batch.Signal(in signalled);
            _ = batch.Submit();
        }
        else
        {
            batch.SubmitAndWait();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The planes are all in one DMA-BUF: importers such as VA-API map only pictures made of a single object.
    /// </remarks>
    public DmaBufAllocation? Allocate(in DmaBufRequest request)
    {
        if (PipeWireMapping.ToMedia(request.Format) is not { } format)
        {
            return null;
        }

        VulkanImage[] images = VulkanPictures.Export(
            engine,
            PicturePlane.Of(format, new VideoSize(request.Width, request.Height)),
            VkImageUsageFlags.TransferDst | VkImageUsageFlags.TransferSrc
        );
        lock (_gate)
        {
            _pictures.Add(request.BufferIndex, images);
        }

        return new DmaBufAllocation([
            .. images.Select(image => new PipeWirePlane(
                image.Plane.Fd,
                (uint)image.Plane.Offset,
                image.Plane.Stride,
                (uint)(image.Plane.Stride * image.Height)
            )),
        ]);
    }

    /// <inheritdoc/>
    public void Release(int bufferIndex)
    {
        lock (_gate)
        {
            if (_pictures.Remove(bufferIndex, out VulkanImage[]? images))
            {
                Dispose(images);
            }
        }
    }

    /// <summary>Keeps every picture from being released until the scope is disposed.</summary>
    /// <returns>The scope.</returns>
    public Lock.Scope Hold() => _gate.EnterScope();

    /// <summary>The picture behind a buffer, to draw into while <see cref="Hold"/> keeps it.</summary>
    /// <param name="bufferIndex">The buffer.</param>
    /// <returns>Its planes; null when the buffer has no picture any more.</returns>
    public VulkanImage[]? Find(int bufferIndex)
    {
        lock (_gate)
        {
            return _pictures.GetValueOrDefault(bufferIndex);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            foreach (VulkanImage[] images in _pictures.Values)
            {
                Dispose(images);
            }

            _pictures.Clear();
        }
    }

    private static void Dispose(VulkanImage[] images)
    {
        foreach (VulkanImage image in images)
        {
            image.Dispose();
        }
    }
}
