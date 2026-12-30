using Agash.StreamTransport.Media;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// One plane of a picture on DMA-BUF memory. The planes of a picture share one Vulkan image and are its plane
/// aspects.
/// </summary>
/// <param name="picture">The picture the plane is in.</param>
/// <param name="aspect">The plane in the image: the color aspect, or one plane of a multi-planar picture.</param>
/// <param name="shape">The plane's format and size.</param>
/// <param name="place">Where the plane lies in its DMA-BUF.</param>
internal sealed class VulkanImage(
    VulkanPicture picture,
    VkImageAspectFlags aspect,
    PicturePlane shape,
    DmaBufPlane place
) : IDisposable
{
    private readonly List<(VkFormat Format, VkImageView View)> _views = [];
    private readonly Lock _viewsGate = new();
    private bool _disposed;

    /// <summary>Gets the image the plane is in.</summary>
    public VkImage Image => picture.Image;

    /// <summary>Gets the plane in the image.</summary>
    public VkImageAspectFlags Aspect { get; } = aspect;

    /// <summary>Gets the plane's width in texels.</summary>
    public int Width { get; } = shape.Width;

    /// <summary>Gets the plane's height in rows.</summary>
    public int Height { get; } = shape.Height;

    /// <summary>Gets the bytes of one texel.</summary>
    public int TexelBytes { get; } = PicturePlane.TexelBytesOf(shape.Format);

    /// <summary>Gets where the plane lies in its DMA-BUF.</summary>
    public DmaBufPlane Plane { get; } = place;

    /// <summary>The plane as the kernels read or write it, in its own format.</summary>
    /// <returns>The view, kept with the image.</returns>
    public VkImageView View() => View(shape.Format);

    /// <summary>
    /// A view of the plane in a format of the same texel size, made on first use and kept with the image: pooled
    /// and imported pictures come back every few frames, each read through one or two formats.
    /// </summary>
    /// <param name="format">The format.</param>
    /// <returns>The view.</returns>
    public VkImageView View(VkFormat format)
    {
        lock (_viewsGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            foreach ((VkFormat made, VkImageView kept) in _views)
            {
                if (made == format)
                {
                    return kept;
                }
            }

            VkImageViewCreateInfo info = new()
            {
                image = Image,
                viewType = VkImageViewType.Image2D,
                format = format,
                subresourceRange = new VkImageSubresourceRange(Aspect, 0, 1, 0, 1),
            };
            picture.Engine.Api.vkCreateImageView(in info, out VkImageView view).CheckResult();
            _views.Add((format, view));
            return view;
        }
    }

    /// <summary>Lets go of the plane, once the GPU is done with it.</summary>
    public void Dispose()
    {
        lock (_viewsGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach ((_, VkImageView view) in _views)
            {
                picture.Engine.Api.vkDestroyImageView(view);
            }

            _views.Clear();
        }

        picture.Release();
    }
}
