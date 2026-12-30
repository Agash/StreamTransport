using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Media.Tests;

[TestClass]
public sealed class MediaTimeTests
{
    [TestMethod]
    public void FromTimestamp_NanosecondTicksPastThreeHours_DoesNotOverflow()
    {
        // Linux and macOS timestamps tick in nanoseconds; ticks * 1e9 overflowed a long after about
        // 2.56 hours of uptime.
        long threeHours = 3L * 3600 * 1_000_000_000;

        var time = MediaTime.FromTimestamp(threeHours, 1_000_000_000);

        Assert.AreEqual(threeHours, time.Nanoseconds);
    }

    [TestMethod]
    public void FromTimestamp_OddFrequency_IsExact()
    {
        // Integer-dividing the frequency first loses precision when it does not divide 1e9.
        var time = MediaTime.FromTimestamp(3_000_000, 3_000_000);

        Assert.AreEqual(1_000_000_000L, time.Nanoseconds);
    }

    [TestMethod]
    public void Subtraction_TwoTimes_IsTheSpanBetween()
    {
        MediaTime earlier = new(1_000_000_000);
        MediaTime later = earlier + TimeSpan.FromMilliseconds(33);

        Assert.AreEqual(TimeSpan.FromMilliseconds(33), later - earlier);
        Assert.IsTrue(earlier < later);
    }

    [TestMethod]
    public void ClockRate_TicksAndBack_RoundTrip()
    {
        ClockRate rtp = new(90_000);

        Assert.AreEqual(90_000 * 3, rtp.ToTicks(TimeSpan.FromSeconds(3)));
        Assert.AreEqual(2999, rtp.ToTicks(TimeSpan.FromMilliseconds(33.333333)));
        Assert.AreEqual(TimeSpan.FromMilliseconds(10), new ClockRate(48_000).ToTimeSpan(480));
    }
}
