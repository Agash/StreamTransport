using Agash.StreamTransport.Media;
using static Agash.StreamTransport.Linux.V4l2.V4l2Native;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>The V4L2 pixel formats the media model has, by fourcc.</summary>
internal static class V4l2Formats
{
    public static readonly uint Yuyv = FourCc("YUYV");
    public static readonly uint Uyvy = FourCc("UYVY");
    public static readonly uint Nv12 = FourCc("NV12");
    public static readonly uint Nv12M = FourCc("NM12");
    public static readonly uint Yu12 = FourCc("YU12");
    public static readonly uint Abgr32 = FourCc("AR24");
    public static readonly uint Rgba32 = FourCc("AB24");

    public static PixelFormat? ToMedia(uint fourcc)
    {
        if (fourcc == Yuyv)
        {
            return PixelFormat.Yuy2;
        }

        if (fourcc == Uyvy)
        {
            return PixelFormat.Uyvy;
        }

        if (fourcc == Nv12 || fourcc == Nv12M)
        {
            return PixelFormat.Nv12;
        }

        if (fourcc == Yu12)
        {
            return PixelFormat.I420;
        }

        if (fourcc == Abgr32)
        {
            return PixelFormat.Bgra;
        }

        return fourcc == Rgba32 ? PixelFormat.Rgba : null;
    }

    // The fourccs a media format is captured in, single-buffer layouts first.
    public static uint[] FromMedia(PixelFormat format) =>
        format switch
        {
            PixelFormat.Yuy2 => [Yuyv],
            PixelFormat.Uyvy => [Uyvy],
            PixelFormat.Nv12 => [Nv12, Nv12M],
            PixelFormat.I420 => [Yu12],
            PixelFormat.Bgra => [Abgr32],
            PixelFormat.Rgba => [Rgba32],
            _ => [],
        };

    // The DRM fourcc of a buffer in this format: the same codes, except the RGB orders.
    public static uint DrmFourCc(PixelFormat format) =>
        format switch
        {
            PixelFormat.Bgra => FourCc("AR24"),
            PixelFormat.Rgba => FourCc("AB24"),
            PixelFormat.I420 => FourCc("YU12"),
            PixelFormat.Nv12 => FourCc("NV12"),
            PixelFormat.Yuy2 => FourCc("YUYV"),
            PixelFormat.Uyvy => FourCc("UYVY"),
            _ => 0,
        };
}
