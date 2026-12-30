using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

// Translations between the Media model and FFmpeg's names for the same things.
internal static class Formats
{
    public static FF.PixelFormat Bgr0 { get; } = FF.PixelFormat.Parse("bgr0");

    public static FF.PixelFormat Rgb0 { get; } = FF.PixelFormat.Parse("rgb0");

    public static FF.PixelFormat Yuva420P { get; } = FF.PixelFormat.Parse("yuva420p");

    public static FF.PixelFormat Yuyv422 { get; } = FF.PixelFormat.Parse("yuyv422");

    public static FF.PixelFormat Uyvy422 { get; } = FF.PixelFormat.Parse("uyvy422");

    // Whether a storage exists on this operating system: DMA-BUFs on Linux, Direct3D on Windows,
    // IOSurfaces on macOS, memory everywhere.
    public static bool OnThisPlatform(VideoStorageKind storage) =>
        storage switch
        {
            VideoStorageKind.DmaBuf => OperatingSystem.IsLinux(),
            VideoStorageKind.D3D11 or VideoStorageKind.D3D12 => OperatingSystem.IsWindows(),
            VideoStorageKind.IOSurface => OperatingSystem.IsMacOS(),
            _ => true,
        };

    // FFmpeg's id for a codec this package implements.
    public static FF.CodecId ToCodecId(VideoCodecId codec)
    {
        if (codec == VideoCodecId.H264)
        {
            return FF.CodecId.H264;
        }

        if (codec == VideoCodecId.H265)
        {
            return FF.CodecId.Hevc;
        }

        if (codec == VideoCodecId.AV1)
        {
            return FF.CodecId.Av1;
        }

        throw new ArgumentOutOfRangeException(
            nameof(codec),
            codec,
            "FFmpeg codecs here are H.264, H.265 and AV1."
        );
    }

    public static FF.PixelFormat ToFFmpeg(PixelFormat format) =>
        format switch
        {
            PixelFormat.Nv12 => FF.PixelFormat.Nv12,
            PixelFormat.P010 => FF.PixelFormat.P010,
            PixelFormat.I420 => FF.PixelFormat.Yuv420P,
            PixelFormat.Bgra => FF.PixelFormat.Bgra,
            PixelFormat.Rgba => FF.PixelFormat.Rgba,
            PixelFormat.Yuva420 => Yuva420P,
            PixelFormat.Yuy2 => Yuyv422,
            PixelFormat.Uyvy => Uyvy422,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, message: null),
        };

    // The Media format FFmpeg's format is, if the Media model has it. BGR0 and RGB0 are BGRA and RGBA
    // with the fourth byte ignored, which is how encoders that take no alpha list them.
    public static PixelFormat? FromFFmpeg(FF.PixelFormat format)
    {
        if (format == FF.PixelFormat.Nv12)
        {
            return PixelFormat.Nv12;
        }

        if (format == FF.PixelFormat.P010)
        {
            return PixelFormat.P010;
        }

        if (format == FF.PixelFormat.Yuv420P)
        {
            return PixelFormat.I420;
        }

        if (format == FF.PixelFormat.Bgra || format == Bgr0)
        {
            return PixelFormat.Bgra;
        }

        if (format == FF.PixelFormat.Rgba || format == Rgb0)
        {
            return PixelFormat.Rgba;
        }

        if (format == Yuva420P)
        {
            return PixelFormat.Yuva420;
        }

        if (format == Yuyv422)
        {
            return PixelFormat.Yuy2;
        }

        return format == Uyvy422 ? PixelFormat.Uyvy : null;
    }

    // The DXGI format a Direct3D surface pool holds for a Media format.
    public static FF.PixelFormat SurfaceSoftwareFormat(PixelFormat format)
    {
        if (format is PixelFormat.Bgra or PixelFormat.Rgba)
        {
            return FF.PixelFormat.Bgra;
        }

        return format == PixelFormat.P010 ? FF.PixelFormat.P010 : FF.PixelFormat.Nv12;
    }

    public static FF.ColorRange ToFFmpeg(ColorRange range) =>
        range switch
        {
            ColorRange.Limited => FF.ColorRange.Limited,
            ColorRange.Full => FF.ColorRange.Full,
            _ => FF.ColorRange.Unspecified,
        };

    public static FF.ColorPrimaries ToFFmpeg(ColorPrimaries primaries) =>
        primaries switch
        {
            ColorPrimaries.Bt601 => FF.ColorPrimaries.Smpte170M,
            ColorPrimaries.Bt709 => FF.ColorPrimaries.Bt709,
            ColorPrimaries.Bt2020 => FF.ColorPrimaries.Bt2020,
            _ => FF.ColorPrimaries.Unspecified,
        };

    public static FF.ColorTransfer ToFFmpeg(TransferFunction transfer) =>
        transfer switch
        {
            TransferFunction.Bt709 => FF.ColorTransfer.Bt709,
            TransferFunction.Srgb => FF.ColorTransfer.Srgb,
            TransferFunction.Pq => FF.ColorTransfer.Pq,
            TransferFunction.Hlg => FF.ColorTransfer.Hlg,
            TransferFunction.Linear => FF.ColorTransfer.Linear,
            _ => FF.ColorTransfer.Unspecified,
        };

    public static FF.ColorSpace ToFFmpeg(ColorMatrix matrix) =>
        matrix switch
        {
            ColorMatrix.Bt601 => FF.ColorSpace.Smpte170M,
            ColorMatrix.Bt709 => FF.ColorSpace.Bt709,
            ColorMatrix.Bt2020 => FF.ColorSpace.Bt2020Ncl,
            ColorMatrix.Identity => FF.ColorSpace.Rgb,
            _ => FF.ColorSpace.Unspecified,
        };

    public static VideoColor FromFFmpeg(FF.Frame frame) =>
        new(
            frame.ColorSpace switch
            {
                FF.ColorSpace.Bt470Bg or FF.ColorSpace.Smpte170M => ColorMatrix.Bt601,
                FF.ColorSpace.Bt709 => ColorMatrix.Bt709,
                FF.ColorSpace.Bt2020Ncl or FF.ColorSpace.Bt2020Cl => ColorMatrix.Bt2020,
                FF.ColorSpace.Rgb => ColorMatrix.Identity,
                _ => ColorMatrix.Unspecified,
            },
            frame.ColorRange switch
            {
                FF.ColorRange.Limited => ColorRange.Limited,
                FF.ColorRange.Full => ColorRange.Full,
                _ => ColorRange.Unspecified,
            },
            frame.ColorPrimaries switch
            {
                FF.ColorPrimaries.Bt470Bg or FF.ColorPrimaries.Smpte170M => ColorPrimaries.Bt601,
                FF.ColorPrimaries.Bt709 => ColorPrimaries.Bt709,
                FF.ColorPrimaries.Bt2020 => ColorPrimaries.Bt2020,
                _ => ColorPrimaries.Unspecified,
            },
            frame.ColorTransfer switch
            {
                FF.ColorTransfer.Bt709 or FF.ColorTransfer.Smpte170M => TransferFunction.Bt709,
                FF.ColorTransfer.Srgb => TransferFunction.Srgb,
                FF.ColorTransfer.Pq => TransferFunction.Pq,
                FF.ColorTransfer.Hlg => TransferFunction.Hlg,
                FF.ColorTransfer.Linear => TransferFunction.Linear,
                _ => TransferFunction.Unspecified,
            }
        );
}
