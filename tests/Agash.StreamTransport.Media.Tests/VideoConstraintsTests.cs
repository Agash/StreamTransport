namespace Agash.StreamTransport.Media.Tests;

[TestClass]
public sealed class VideoConstraintsTests
{
    private static readonly VideoConstraints _webcam = VideoConstraints.Cpu(PixelFormat.Nv12) with
    {
        Canvas = new VideoSize(1920, 1080),
    };

    [TestMethod]
    [DataRow(1920, 1080, 1920, 1080)]
    [DataRow(1280, 720, 1920, 1080)]
    [DataRow(3840, 2160, 1920, 1080)]
    [DataRow(1080, 1920, 606, 1080)]
    [DataRow(640, 480, 1440, 1080)]
    [DataRow(2560, 1080, 1920, 810)]
    [DataRow(4000, 1, 1920, 2)]
    public void Fit_Canvas_KeepsTheShapeInEvenNumbers(
        int width,
        int height,
        int fitWidth,
        int fitHeight
    ) =>
        Assert.AreEqual(
            new VideoSize(fitWidth, fitHeight),
            _webcam.Fit(new VideoSize(width, height))
        );

    [TestMethod]
    public void Fit_NoCanvas_LeavesThePictureAlone() =>
        Assert.AreEqual(
            new VideoSize(333, 77),
            VideoConstraints.Cpu(PixelFormat.Nv12).Fit(new VideoSize(333, 77))
        );
}
