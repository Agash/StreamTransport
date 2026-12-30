using Agash.StreamTransport.Linux.Vulkan;
using Agash.StreamTransport.Media;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>
/// The pictures behind a node's shared buffers, by buffer. Not synchronised: the sink uses it holding its lock.
/// </summary>
internal sealed class SharedPictures
{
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

    /// <summary>Backs a buffer with a new picture, in place of the one it had.</summary>
    /// <param name="engine">The GPU.</param>
    /// <param name="buffer">The buffer.</param>
    /// <param name="format">The picture's format.</param>
    /// <param name="size">Its size.</param>
    /// <returns>
    /// Its planes, all in one DMA-BUF: importers such as VA-API map only pictures made of a single object.
    /// </returns>
    public ReadOnlySpan<VulkanImage> Back(
        VulkanEngine engine,
        int buffer,
        PixelFormat format,
        VideoSize size
    )
    {
        VulkanImage[] planes = VulkanPictures.Export(
            engine,
            PicturePlane.Of(format, size),
            VkImageUsageFlags.TransferDst | VkImageUsageFlags.TransferSrc
        );
        Release(buffer);
        _pictures.Add(buffer, planes);
        return planes;
    }

    /// <summary>The picture behind a buffer.</summary>
    /// <param name="buffer">The buffer.</param>
    /// <returns>Its planes; null when the buffer has none any more.</returns>
    public VulkanImage[]? Find(int buffer) => _pictures.GetValueOrDefault(buffer);

    /// <summary>Lets go of the picture behind a buffer.</summary>
    /// <param name="buffer">The buffer.</param>
    public void Release(int buffer)
    {
        if (_pictures.Remove(buffer, out VulkanImage[]? planes))
        {
            Dispose(planes);
        }
    }

    /// <summary>Lets go of every picture.</summary>
    public void Clear()
    {
        foreach (VulkanImage[] planes in _pictures.Values)
        {
            Dispose(planes);
        }

        _pictures.Clear();
    }

    private static void Dispose(VulkanImage[] planes)
    {
        foreach (VulkanImage plane in planes)
        {
            plane.Dispose();
        }
    }
}
