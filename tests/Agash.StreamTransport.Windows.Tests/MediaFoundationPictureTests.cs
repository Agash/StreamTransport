using System.Globalization;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.MediaFoundation;

namespace Agash.StreamTransport.Windows.Tests;

// Pictures laid out as cameras lay them out: rows padded past the picture, and RGB with its bottom row first.
[TestClass]
[OSCondition(OperatingSystems.Windows)]
public sealed class MediaFoundationPictureTests
{
    private static readonly MediaTimestamp _time = MediaTimestamp.Captured(new MediaTime(7));

    [TestMethod]
    [DataRow(PixelFormat.Nv12, new[] { 32, 16 }, new[] { 8, 8 })]
    [DataRow(PixelFormat.I420, new[] { 32, 8, 8 }, new[] { 8, 4, 4 })]
    [DataRow(PixelFormat.Yuy2, new[] { 32 }, new[] { 8 })]
    public void Frame_PaddedRows_KeepsThePitchOfEveryPlane(
        PixelFormat format,
        int[] lengths,
        int[] strides
    )
    {
        MediaFoundationPicture picture = new(
            new VideoFormat(format, 4, 4),
            VideoColor.Bt709,
            StatedStride: null
        );
        byte[] memory = [.. Enumerable.Range(0, lengths.Sum()).Select(static i => (byte)i)];

        VideoFrame frame = picture.Frame(memory, 8, _time);

        Assert.AreEqual(lengths.Length, frame.PlaneCount);
        Assert.IsTrue(frame.Storage.TryGetValue(out CpuImage image));
        int start = 0;
        for (int plane = 0; plane < lengths.Length; plane++)
        {
            Assert.AreEqual(strides[plane], image.Planes[plane].Stride, $"plane {plane}");
            Assert.AreSequenceEqual(
                memory[start..(start + lengths[plane])],
                frame.GetPlane(plane).ToArray(),
                string.Create(CultureInfo.InvariantCulture, $"plane {plane}")
            );
            start += lengths[plane];
        }
    }

    [TestMethod]
    public void Frame_BottomRowFirst_SaysHowToTurnItUpright()
    {
        MediaFoundationPicture picture = new(
            new VideoFormat(PixelFormat.Bgra, 2, 2),
            VideoColor.Srgb,
            StatedStride: -8
        );

        VideoFrame flipped = picture.Frame(new byte[16], picture.Stride, _time);
        VideoFrame upright = picture.Frame(new byte[16], 8, _time);

        Assert.AreEqual(
            new VideoOrientation(VideoRotation.Rotate180, Mirrored: true),
            flipped.Orientation
        );
        Assert.AreEqual(default, upright.Orientation);
        Assert.IsTrue(flipped.Storage.TryGetValue(out CpuImage image));
        Assert.AreEqual(8, image.Planes[0].Stride);
    }

    [TestMethod]
    [DataRow(PixelFormat.Nv12, 6)]
    [DataRow(PixelFormat.Yuy2, 12)]
    [DataRow(PixelFormat.Bgra, 24)]
    public void Stride_NotStated_IsThatOfPackedRows(PixelFormat format, int expected)
    {
        MediaFoundationPicture picture = new(
            new VideoFormat(format, 6, 4),
            VideoColor.Bt709,
            StatedStride: null
        );

        Assert.AreEqual(expected, picture.Stride);
        Assert.AreEqual(expected, (picture with { StatedStride = 0 }).Stride);
    }
}
