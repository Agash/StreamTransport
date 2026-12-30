using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>DRM fourccs of the pictures this package makes and reads.</summary>
internal static class DrmFourcc
{
    /// <summary>NV12: a luma plane and an interleaved CbCr plane.</summary>
    public const uint Nv12 = 0x3231564E;

    /// <summary>ARGB8888, which is B, G, R, A in memory: <see cref="PixelFormat.Bgra"/>.</summary>
    public const uint Argb8888 = 0x34325241;

    /// <summary>ABGR8888, which is R, G, B, A in memory: <see cref="PixelFormat.Rgba"/>.</summary>
    public const uint Abgr8888 = 0x34324241;

    /// <summary>XRGB8888, BGRA without alpha.</summary>
    public const uint Xrgb8888 = 0x34325258;

    /// <summary>XBGR8888, RGBA without alpha.</summary>
    public const uint Xbgr8888 = 0x34324258;

    public static uint Of(PixelFormat format) =>
        format switch
        {
            PixelFormat.Nv12 => Nv12,
            PixelFormat.Bgra => Argb8888,
            PixelFormat.Rgba => Abgr8888,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, message: null),
        };

    public static PixelFormat? ToPixelFormat(uint fourcc) =>
        fourcc switch
        {
            Nv12 => PixelFormat.Nv12,
            Argb8888 or Xrgb8888 => PixelFormat.Bgra,
            Abgr8888 or Xbgr8888 => PixelFormat.Rgba,
            _ => null,
        };
}
