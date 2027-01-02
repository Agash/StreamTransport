using Agash.StreamTransport.Linux.V4l2;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Linux.Tests;

[TestClass]
[OSCondition(OperatingSystems.Linux)]
public sealed class WebcamPictureTests
{
    private static readonly VideoSize _size = new(8, 4);

    [TestMethod]
    [DataRow(PixelFormat.Nv12, (byte)16, (byte)128)]
    [DataRow(PixelFormat.I420, (byte)16, (byte)128)]
    [DataRow(PixelFormat.Yuy2, (byte)16, (byte)128)]
    [DataRow(PixelFormat.Uyvy, (byte)128, (byte)128)]
    [DataRow(PixelFormat.Bgra, (byte)0, (byte)255)]
    public void New_IsBlack(PixelFormat format, byte first, byte last)
    {
        byte[] pixels = new WebcamPicture(format, _size).Pixels.ToArray();

        Assert.HasCount(PlaneLayout.PackedSize(format, _size), pixels);
        Assert.AreEqual(first, pixels[0]);
        Assert.AreEqual(format == PixelFormat.Uyvy ? (byte)16 : last, pixels[^1]);
    }

    [TestMethod]
    public void Draw_NarrowFrame_StandsInTheMiddleOfBlack()
    {
        WebcamPicture picture = new(PixelFormat.Nv12, _size);

        Draw(picture, new VideoSize(4, 4), 200);

        byte[] row = [16, 16, 200, 200, 200, 200, 16, 16];
        byte[] chroma = [128, 128, 200, 200, 200, 200, 128, 128];
        Assert.AreSequenceEqual(
            [.. row, .. row, .. row, .. row, .. chroma, .. chroma],
            picture.Pixels.ToArray()
        );
    }

    [TestMethod]
    public void Draw_FlatFrame_StandsInTheMiddleOfBlack()
    {
        WebcamPicture picture = new(PixelFormat.Nv12, new VideoSize(4, 8));

        Draw(picture, new VideoSize(4, 4), 200);

        byte[] luma = picture.Pixels[..32].ToArray();
        Assert.IsTrue(luma.Take(8).All(static v => v == 16));
        Assert.IsTrue(luma.Skip(8).Take(16).All(static v => v == 200));
        Assert.IsTrue(luma.Skip(24).All(static v => v == 16));
    }

    [TestMethod]
    public void Draw_SmallerFrameAfterALargerOne_LeavesNothingOfIt()
    {
        WebcamPicture picture = new(PixelFormat.Nv12, _size);

        Draw(picture, _size, 90);
        Draw(picture, new VideoSize(4, 4), 200);

        Assert.DoesNotContain((byte)90, picture.Pixels.ToArray());
    }

    [TestMethod]
    public void Draw_FrameLargerThanThePicture_Throws() =>
        _ = Assert.ThrowsExactly<ArgumentException>(static () =>
            Draw(new WebcamPicture(PixelFormat.Nv12, _size), new VideoSize(16, 4), 1)
        );

    private static void Draw(WebcamPicture picture, VideoSize size, byte value)
    {
        byte[] pixels = new byte[PlaneLayout.PackedSize(PixelFormat.Nv12, size)];
        pixels.AsSpan().Fill(value);
        picture.Draw(
            new VideoFrame(
                new CpuImage(PlaneLayout.Packed(PixelFormat.Nv12, size)),
                new VideoFormat(PixelFormat.Nv12, size.Width, size.Height),
                MediaTimestamp.Captured(MediaTime.Zero),
                pixels
            )
        );
    }
}
