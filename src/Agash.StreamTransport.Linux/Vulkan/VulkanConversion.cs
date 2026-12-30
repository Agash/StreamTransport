using Agash.StreamTransport.Conversion;
using Agash.StreamTransport.Media;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>One stream's conversions between RGB and NV12, recorded into batches.</summary>
/// <param name="engine">The GPU.</param>
/// <param name="output">What is made.</param>
/// <param name="processing">What was asked.</param>
internal sealed class VulkanConversion(
    VulkanEngine engine,
    VideoStreamDescription output,
    VideoProcessing processing
)
{
    /// <summary>Gets the colour of what is made.</summary>
    public VideoColor Colour { get; } =
        output.PixelFormat == PixelFormat.Nv12
            ? processing.Color ?? VideoColor.Bt709
            : VideoColor.Srgb;

    /// <summary>Records the conversion of a producer's BGRA or RGBA picture.</summary>
    /// <param name="batch">The batch.</param>
    /// <param name="image">The picture.</param>
    /// <param name="format">Its format.</param>
    /// <param name="into">The NV12 picture written.</param>
    public void ToYuv(
        in VulkanBatch batch,
        in DmaBufImage image,
        VideoFormat format,
        PooledDmaBuf into
    )
    {
        ImportCache.Lease import = engine.Imports.Import(
            in image,
            format.PixelFormat,
            format.CodedSize,
            VkImageUsageFlags.Sampled
        );
        batch.Then(import);
        batch.Acquire(import.Planes);
        ToYuv(in batch, import.Planes[0], format.VisibleRect, into);
    }

    /// <summary>
    /// Records the conversion of a BGRA or RGBA image the batch has acquired, packing its alpha when asked.
    /// </summary>
    /// <param name="batch">The batch.</param>
    /// <param name="source">The image.</param>
    /// <param name="visible">The part of it that is the picture.</param>
    /// <param name="into">The NV12 picture written.</param>
    public void ToYuv(
        in VulkanBatch batch,
        VulkanImage source,
        VideoRect visible,
        PooledDmaBuf into
    )
    {
        VideoSize size = output.Size;
        var parameters = RgbToYuvParameters.For(size, processing.Alpha, Colour, visible);
        batch.Acquire(into.Planes);
        engine.RgbToYuv.Run(
            in batch,
            in parameters,
            size.Width / 2,
            size.Height / 2,
            source.View(),
            into.Planes[0].View(),
            into.Planes[1].View()
        );
        batch.Release(into.Planes);
    }

    /// <summary>Records the conversion of a producer's NV12 picture, unpacking its alpha when asked.</summary>
    /// <param name="batch">The batch.</param>
    /// <param name="image">The picture.</param>
    /// <param name="format">Its format.</param>
    /// <param name="colour">Its colour.</param>
    /// <param name="into">The BGRA or RGBA image written.</param>
    public void ToRgb(
        in VulkanBatch batch,
        in DmaBufImage image,
        VideoFormat format,
        VideoColor colour,
        VulkanImage into
    )
    {
        ImportCache.Lease import = engine.Imports.Import(
            in image,
            PixelFormat.Nv12,
            format.CodedSize,
            VkImageUsageFlags.Storage
        );
        batch.Then(import);
        VideoSize size = output.Size;
        var parameters = YuvToRgbParameters.For(
            size,
            processing.Alpha,
            colour,
            format.VisibleRect,
            swapRedBlue: output.PixelFormat == PixelFormat.Bgra
        );
        batch.Acquire(import.Planes);
        batch.Acquire(into);

        // Written through an RGBA view whatever the memory order; the kernel swaps for BGRA.
        engine.YuvToRgb.Run(
            in batch,
            in parameters,
            size.Width,
            size.Height,
            import.Planes[0].View(),
            import.Planes[1].View(),
            into.View(VkFormat.R8G8B8A8Unorm)
        );
        batch.Release(into);
    }
}
