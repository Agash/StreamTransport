using Agash.StreamTransport.Linux.V4l2;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Linux.Tests;

/// <summary>What videodev2.h's V4L2_MAP_*_DEFAULT macros make of a format that leaves its colour unsaid.</summary>
[TestClass]
[OSCondition(OperatingSystems.Linux)]
public sealed class V4l2ColorTests
{
    [TestMethod]
    [DataRow(
        1u,
        ColorMatrix.Bt601,
        ColorRange.Limited,
        ColorPrimaries.Bt601,
        TransferFunction.Bt709
    )]
    [DataRow(
        3u,
        ColorMatrix.Bt709,
        ColorRange.Limited,
        ColorPrimaries.Bt709,
        TransferFunction.Bt709
    )]
    [DataRow(7u, ColorMatrix.Bt601, ColorRange.Full, ColorPrimaries.Bt709, TransferFunction.Srgb)]
    [DataRow(
        8u,
        ColorMatrix.Bt601,
        ColorRange.Limited,
        ColorPrimaries.Bt709,
        TransferFunction.Srgb
    )]
    [DataRow(
        10u,
        ColorMatrix.Bt2020,
        ColorRange.Limited,
        ColorPrimaries.Bt2020,
        TransferFunction.Bt709
    )]
    public void Of_ColorspaceAlone_FollowsTheKernelsDefaults(
        uint colorspace,
        ColorMatrix matrix,
        ColorRange range,
        ColorPrimaries primaries,
        TransferFunction transfer
    )
    {
        VideoColor colour = V4l2Color.Of(colorspace, 0, 0, 0, PixelFormat.Nv12);

        Assert.AreEqual(new VideoColor(matrix, range, primaries, transfer), colour);
    }

    [TestMethod]
    public void Of_Hdr10Capture_IsPqInBt2020()
    {
        VideoColor colour = V4l2Color.Of(10, 6, 2, 7, PixelFormat.Nv12);

        Assert.AreEqual(
            new VideoColor(
                ColorMatrix.Bt2020,
                ColorRange.Limited,
                ColorPrimaries.Bt2020,
                TransferFunction.Pq
            ),
            colour
        );
    }

    [TestMethod]
    public void Of_Rgb_HasNoMatrixAndIsFullRange()
    {
        VideoColor colour = V4l2Color.Of(8, 0, 0, 0, PixelFormat.Bgra);

        Assert.AreEqual(ColorMatrix.Identity, colour.Matrix);
        Assert.AreEqual(ColorRange.Full, colour.Range);
    }
}
