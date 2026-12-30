using Agash.StreamTransport.Media;
using Agash.StreamTransport.Streams;

namespace Agash.StreamTransport.Tests;

/// <summary>A cap thins what is too fast and leaves an uneven source at the cap alone.</summary>
[TestClass]
public sealed class FrameRateCapTests
{
    [TestMethod]
    public void Accepts_UnevenFramesAtTheCap_KeepsAll()
    {
        FrameRateCap cap = new(60);
        Random random = new(1);
        int accepted = 0;
        for (int i = 0; i < 6000; i++)
        {
            accepted += cap.Accepts(At((i / 60.0) + (random.NextDouble() * 0.008))) ? 1 : 0;
        }

        Assert.AreEqual(6000, accepted);
    }

    [TestMethod]
    [DataRow(120, 60)]
    [DataRow(144, 60)]
    [DataRow(75, 60)]
    [DataRow(60, 24)]
    public void Accepts_SourceFasterThanTheCap_ThinsToTheCap(int source, int most)
    {
        FrameRateCap cap = new(most);
        int accepted = Enumerable
            .Range(0, source * 10)
            .Count(i => cap.Accepts(At((double)i / source)));

        Assert.AreEqual(most * 10, accepted, 2);
    }

    [TestMethod]
    public void Accepts_AfterAPauseOrAStepBack_StartsOver()
    {
        FrameRateCap cap = new(60);
        Assert.IsTrue(cap.Accepts(At(10)));

        Assert.IsTrue(cap.Accepts(At(20)), "after a pause");
        Assert.IsFalse(cap.Accepts(At(20.001)), "the pause gives no credit for frames in a burst");
        Assert.IsTrue(cap.Accepts(At(5)), "after the clock stepped back");
    }

    private static MediaTime At(double seconds) => MediaTime.Zero + TimeSpan.FromSeconds(seconds);
}
