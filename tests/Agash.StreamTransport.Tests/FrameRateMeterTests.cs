using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.TestSignal;
using Microsoft.Extensions.DependencyInjection;

namespace Agash.StreamTransport.Tests;

[TestClass]
public sealed class FrameRateMeterTests
{
    [TestMethod]
    public void Observe_SixtyFramesASecond_MeasuresSixtyAfterASecond()
    {
        var meter = new Agash.StreamTransport.Streams.FrameRateMeter(30);
        for (int i = 0; i < 30; i++)
        {
            meter.Observe(new MediaTime(i * 16_666_667L));
        }

        Assert.AreEqual(30, meter.FramesPerSecond, "half a second is not enough to judge");
        for (int i = 30; i < 90; i++)
        {
            meter.Observe(new MediaTime(i * 16_666_667L));
        }

        Assert.AreEqual(60, meter.FramesPerSecond, 0.5);
        Assert.IsTrue(
            Agash.StreamTransport.Streams.FrameRateMeter.Moved(30, meter.FramesPerSecond)
        );
        Assert.IsFalse(
            Agash.StreamTransport.Streams.FrameRateMeter.Moved(59, meter.FramesPerSecond)
        );
    }
}
