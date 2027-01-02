using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>Black in the formats a webcam is written in: video-range luma with neutral chroma, or opaque RGB.</summary>
internal static class BlackPicture
{
    private const byte Luma = 16;
    private const byte Chroma = 128;

    /// <summary>Makes a packed picture black.</summary>
    /// <param name="picture">The picture.</param>
    /// <param name="format">Its format.</param>
    /// <param name="size">Its size.</param>
    public static void Fill(Span<byte> picture, PixelFormat format, VideoSize size)
    {
        switch (format)
        {
            case PixelFormat.Nv12 or PixelFormat.I420:
                int luma = size.Width * size.Height;
                picture[..luma].Fill(Luma);
                picture[luma..].Fill(Chroma);
                break;
            case PixelFormat.Yuy2:
                Repeat(picture, [Luma, Chroma]);
                break;
            case PixelFormat.Uyvy:
                Repeat(picture, [Chroma, Luma]);
                break;
            case PixelFormat.Bgra or PixelFormat.Rgba:
                Repeat(picture, [0, 0, 0, byte.MaxValue]);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, message: null);
        }
    }

    private static void Repeat(Span<byte> picture, ReadOnlySpan<byte> pixels)
    {
        for (int i = 0; i < picture.Length; i++)
        {
            picture[i] = pixels[i % pixels.Length];
        }
    }
}
