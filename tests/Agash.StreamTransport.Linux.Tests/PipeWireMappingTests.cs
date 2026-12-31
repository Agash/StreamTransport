using Agash.StreamTransport.Linux.PipeWire;
using Agash.StreamTransport.Media;
using PipeWire.NET.Media;
using PipeWireFormat = PipeWire.NET.Media.PixelFormat;
using PixelFormat = Agash.StreamTransport.Media.PixelFormat;

namespace Agash.StreamTransport.Linux.Tests;

[TestClass]
[OSCondition(OperatingSystems.Linux)]
public sealed class PipeWireMappingTests
{
    private static readonly MediaTime _now = new(1_000_000_000_000);

    [TestMethod]
    public void Timestamp_OnTheMonotonicClock_IsTheCaptureTime()
    {
        TimeSpan pts = _now - MediaTime.Zero - TimeSpan.FromMilliseconds(20);
        Assert.AreEqual(
            MediaTimestamp.Captured(MediaTime.Zero + pts),
            PipeWireMapping.Timestamp(pts, TimeSpan.FromTicks(5), _now)
        );
    }

    [TestMethod]
    public void Timestamp_OnAClockOfItsOwn_FallsBackToTheQueuedCycle()
    {
        TimeSpan queued = _now - MediaTime.Zero - TimeSpan.FromMilliseconds(1);
        Assert.AreEqual(
            MediaTimestamp.Observed(MediaTime.Zero + queued),
            PipeWireMapping.Timestamp(TimeSpan.FromMilliseconds(40), queued, _now),
            "a running time from zero is not a monotonic time"
        );
        Assert.AreEqual(
            MediaTimestamp.Observed(_now),
            PipeWireMapping.Timestamp(presentation: null, queued: null, _now)
        );
    }

    [TestMethod]
    public void Formats_RoundTripWhatBothSidesHave()
    {
        PixelFormat[] formats =
        [
            PixelFormat.Bgra,
            PixelFormat.Rgba,
            PixelFormat.Nv12,
            PixelFormat.I420,
        ];
        foreach (PixelFormat format in formats)
        {
            // ! The test fails here when there is none.
            Assert.AreEqual(
                format,
                PipeWireMapping.ToMedia(PipeWireMapping.ToPipeWire(format)!.Value)
            );
        }

        Assert.AreEqual(PixelFormat.Bgra, PipeWireMapping.ToMedia(PipeWireFormat.Bgrx));
        Assert.IsNull(PipeWireMapping.ToMedia(PipeWireFormat.Yuyv));
        Assert.IsNull(PipeWireMapping.ToPipeWire(PixelFormat.P010));
    }

    [TestMethod]
    public void Color_UnstatedRgbIsFullRangeIdentity()
    {
        VideoColor rgb = PipeWireMapping.ToMedia(VideoColorInfo.Unknown, PixelFormat.Bgra);
        Assert.AreEqual(ColorMatrix.Identity, rgb.Matrix);
        Assert.AreEqual(ColorRange.Full, rgb.Range);

        VideoColor yuv = PipeWireMapping.ToMedia(
            new VideoColorInfo(
                VideoColorRange.Limited,
                VideoColorMatrix.Bt709,
                VideoTransferFunction.Bt709,
                VideoColorPrimaries.Bt709,
                VideoChromaSite.CositedHorizontally
            ),
            PixelFormat.Nv12
        );
        Assert.AreEqual(VideoColor.Bt709, yuv);
    }

    [TestMethod]
    public void Color_RoundTripsThroughWhatAProducerDeclares()
    {
        VideoColor[] colours =
        [
            VideoColor.Bt709,
            VideoColor.Srgb,
            new(
                ColorMatrix.Bt2020,
                ColorRange.Limited,
                ColorPrimaries.Bt2020,
                TransferFunction.Pq,
                ChromaSiting.TopLeft
            ),
            new(
                ColorMatrix.Bt601,
                ColorRange.Full,
                ColorPrimaries.Bt601,
                TransferFunction.Bt709,
                ChromaSiting.Center
            ),
        ];
        foreach (VideoColor colour in colours)
        {
            PixelFormat format =
                colour.Matrix == ColorMatrix.Identity ? PixelFormat.Bgra : PixelFormat.Nv12;
            Assert.AreEqual(
                colour,
                PipeWireMapping.ToMedia(PipeWireMapping.ToPipeWire(colour), format)
            );
        }
    }
}
