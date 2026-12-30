using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>One plane of a picture, as the kernels and copies see it.</summary>
/// <param name="Format">The texels' format.</param>
/// <param name="Width">The plane's width in texels.</param>
/// <param name="Height">The plane's height in rows.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct PicturePlane(VkFormat Format, int Width, int Height)
{
    /// <summary>The planes of a picture: luma and chroma for NV12, one for BGRA and RGBA.</summary>
    /// <param name="format">The pixel format.</param>
    /// <param name="size">The picture's size.</param>
    /// <returns>The planes.</returns>
    public static PicturePlane[] Of(PixelFormat format, VideoSize size) =>
        format switch
        {
            PixelFormat.Nv12 =>
            [
                new(VkFormat.R8Unorm, size.Width, size.Height),
                new(VkFormat.R8G8Unorm, (size.Width + 1) / 2, (size.Height + 1) / 2),
            ],
            PixelFormat.Bgra => [new(VkFormat.B8G8R8A8Unorm, size.Width, size.Height)],
            PixelFormat.Rgba => [new(VkFormat.R8G8B8A8Unorm, size.Width, size.Height)],
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, message: null),
        };

    /// <summary>The bytes of one texel.</summary>
    /// <param name="format">The texel's format.</param>
    /// <returns>Its bytes.</returns>
    public static int TexelBytesOf(VkFormat format) =>
        format switch
        {
            VkFormat.R8Unorm => 1,
            VkFormat.R8G8Unorm => 2,
            _ => 4,
        };
}
