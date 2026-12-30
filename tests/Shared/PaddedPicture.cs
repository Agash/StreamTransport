using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Tests;

/// <summary>
/// A picture for the tests of the visible part. A frame may be larger than its picture (a decoder's padding, a
/// cropped capture), and what is around the picture must never be seen: each path gives the same for a picture
/// <see cref="Alone"/> and for the same one inside a larger frame of other pixels, <see cref="Around"/>.
/// </summary>
/// <param name="Format">The frame's format, with where the picture is in it.</param>
/// <param name="Planes">Its planes, rows back to back.</param>
internal sealed record PaddedPicture(VideoFormat Format, byte[][] Planes)
{
    public static readonly VideoSize Size = new(64, 32);

    private static readonly VideoRect _inside = new(16, 8, Size.Width, Size.Height);
    private static readonly VideoSize _coded = new(112, 56);

    public VideoColor Color =>
        Format.PixelFormat == PixelFormat.Nv12 ? VideoColor.Bt709 : VideoColor.Srgb;

    public static PaddedPicture Alone(PixelFormat format) =>
        Make(
            new VideoFormat(format, Size.Width, Size.Height),
            new VideoRect(0, 0, Size.Width, Size.Height)
        );

    public static PaddedPicture Around(PixelFormat format) =>
        Make(new VideoFormat(format, _coded, _inside), _inside);

    /// <summary>Asserts that two pictures are alike, but for a step of rounding.</summary>
    /// <param name="expected">The one.</param>
    /// <param name="actual">The other.</param>
    public static void AssertAlike(byte[][] expected, byte[][] actual)
    {
        Assert.HasCount(expected.Length, actual);
        for (int plane = 0; plane < expected.Length; plane++)
        {
            Assert.HasCount(expected[plane].Length, actual[plane]);
            for (int i = 0; i < expected[plane].Length; i++)
            {
                Assert.AreEqual(
                    expected[plane][i],
                    actual[plane][i],
                    1.0,
                    $"Plane {plane}, byte {i}."
                );
            }
        }
    }

    /// <summary>The picture as a frame in memory.</summary>
    /// <returns>The frame.</returns>
    public VideoFrame InMemory() =>
        new(
            new CpuImage(PlaneLayout.Packed(Format.PixelFormat, Format.CodedSize)),
            Format,
            MediaTimestamp.Captured(new MediaTime(42)),
            Planes.SelectMany(static p => p).ToArray(),
            color: Color
        );

    // A smooth picture inside the rectangle, and its loudest opposite around it.
    private static PaddedPicture Make(VideoFormat format, VideoRect inside)
    {
        VideoSize size = format.CodedSize;
        if (format.PixelFormat == PixelFormat.Bgra)
        {
            return new PaddedPicture(format, [Plane(size.Width, size.Height, 4, inside)]);
        }

        VideoRect chroma = new(inside.X / 2, inside.Y / 2, inside.Width / 2, inside.Height / 2);
        return new PaddedPicture(
            format,
            [
                Plane(size.Width, size.Height, 1, inside),
                Plane(size.Width / 2, size.Height / 2, 2, chroma),
            ]
        );
    }

    private static byte[] Plane(int width, int height, int channels, VideoRect inside)
    {
        byte[] plane = new byte[width * height * channels];
        for (int i = 0; i < plane.Length; i++)
        {
            int x = (i / channels % width) - inside.X;
            int y = (i / channels / width) - inside.Y;
            bool within = x >= 0 && x < inside.Width && y >= 0 && y < inside.Height;
            plane[i] = within ? (byte)(70 + x + y + (10 * (i % channels))) : (byte)255;
        }

        return plane;
    }
}
