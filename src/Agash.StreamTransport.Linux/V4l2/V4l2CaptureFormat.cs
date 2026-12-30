using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using static Agash.StreamTransport.Linux.V4l2.V4l2Native;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>The format a capture node was set to, read alike from its single- and multi-planar description.</summary>
/// <param name="FourCc">Its V4L2 pixel format.</param>
/// <param name="Picture">The pictures it makes.</param>
/// <param name="Color">Their colour.</param>
/// <param name="Planes">Where their planes are.</param>
internal sealed record V4l2CaptureFormat(
    uint FourCc,
    VideoFormat Picture,
    VideoColor Color,
    ImmutableArray<CapturePlane> Planes
)
{
    /// <summary>
    /// The alignment GPUs import linear rows and planes at: 256 bytes for AMD, the most of the desktop vendors.
    /// </summary>
    public const int ImportAlignment = 256;

    /// <summary>Gets how many memory planes a buffer has.</summary>
    public int MemoryPlanes => Planes.Max(static p => p.Memory) + 1;

    /// <summary>Gets a value indicating whether a GPU can import the buffers.</summary>
    public bool Imports =>
        Planes.All(static p => p.Stride % ImportAlignment == 0 && p.Offset % ImportAlignment == 0);

    /// <summary>The request for a mode in one of its V4L2 formats.</summary>
    /// <param name="type">The node's buffer type.</param>
    /// <param name="mode">The mode.</param>
    /// <param name="fourcc">The V4L2 pixel format.</param>
    /// <returns>The request, its rows padded for GPUs where the driver can.</returns>
    public static Format Request(uint type, VideoInputMode mode, uint fourcc)
    {
        Format format = new() { Type = type };
        uint stride = AlignedStride(mode);
        if (type == BufTypeVideoCaptureMplane)
        {
            format.PixMp.Width = (uint)mode.Size.Width;
            format.PixMp.Height = (uint)mode.Size.Height;
            format.PixMp.PixelFormat = fourcc;
            format.PixMp.Field = FieldNone;
            format.PixMp.Planes[0].BytesPerLine = stride;
        }
        else
        {
            format.Pix.Width = (uint)mode.Size.Width;
            format.Pix.Height = (uint)mode.Size.Height;
            format.Pix.PixelFormat = fourcc;
            format.Pix.Field = FieldNone;
            format.Pix.BytesPerLine = stride;
        }

        return format;
    }

    /// <summary>Reads what the driver answered.</summary>
    /// <param name="format">Its answer.</param>
    /// <param name="pixels">The media format of its V4L2 pixel format.</param>
    /// <returns>The format.</returns>
    public static V4l2CaptureFormat Of(in Format format, PixelFormat pixels)
    {
        if (format.Type == BufTypeVideoCaptureMplane)
        {
            PixFormatMplane multi = format.PixMp;
            return new V4l2CaptureFormat(
                multi.PixelFormat,
                new VideoFormat(pixels, (int)multi.Width, (int)multi.Height),
                V4l2Color.Of(
                    multi.Colorspace,
                    multi.YcbcrEncoding,
                    multi.Quantization,
                    multi.TransferFunction,
                    pixels
                ),
                multi.PlaneCount > 1
                    ? Separate(in multi, pixels)
                    : Contiguous((int)multi.Planes[0].BytesPerLine, (int)multi.Height, pixels)
            );
        }

        PixFormat single = format.Pix;
        return new V4l2CaptureFormat(
            single.PixelFormat,
            new VideoFormat(pixels, (int)single.Width, (int)single.Height),
            V4l2Color.Of(
                single.Colorspace,
                single.YcbcrEncoding,
                single.Quantization,
                single.TransferFunction,
                pixels
            ),
            Contiguous((int)single.BytesPerLine, (int)single.Height, pixels)
        );
    }

    // One memory plane per plane of the picture (NV12M and its kin).
    private static ImmutableArray<CapturePlane> Separate(
        in PixFormatMplane format,
        PixelFormat pixels
    )
    {
        ImmutableArray<CapturePlane>.Builder planes = ImmutableArray.CreateBuilder<CapturePlane>(
            PlaneLayout.PlaneCount(pixels)
        );
        for (int i = 0; i < planes.Capacity; i++)
        {
            planes.Add(new CapturePlane(i, 0, (int)format.Planes[i].BytesPerLine));
        }

        return planes.MoveToImmutable();
    }

    // The planes one after another in one memory plane; chroma of I420 at half the pitch.
    private static ImmutableArray<CapturePlane> Contiguous(
        int stride,
        int height,
        PixelFormat pixels
    )
    {
        ImmutableArray<CapturePlane>.Builder planes = ImmutableArray.CreateBuilder<CapturePlane>(
            PlaneLayout.PlaneCount(pixels)
        );
        int offset = 0;
        for (int i = 0; i < planes.Capacity; i++)
        {
            int pitch = pixels == PixelFormat.I420 && i > 0 ? stride / 2 : stride;
            planes.Add(new CapturePlane(0, offset, pitch));
            offset += pitch * PlaneLayout.PlaneRows(pixels, i, height);
        }

        return planes.MoveToImmutable();
    }

    private static uint AlignedStride(VideoInputMode mode)
    {
        int stride = PlaneLayout.Packed(mode.PixelFormat, mode.Size)[0].Stride;
        return (uint)((stride + ImportAlignment - 1) / ImportAlignment * ImportAlignment);
    }
}
