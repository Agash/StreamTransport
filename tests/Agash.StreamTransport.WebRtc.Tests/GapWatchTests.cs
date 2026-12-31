using Agash.StreamTransport.WebRtc.Transport;
using Microsoft.Extensions.Time.Testing;

namespace Agash.StreamTransport.WebRtc.Tests;

[TestClass]
public sealed class GapWatchTests
{
    [TestMethod]
    [DataRow(2, 100)]
    [DataRow(80, 200)]
    [DataRow(300, 750)]
    public void Gap_GetsTheTimeOfARepairAndARetry(int roundTrip, int patience)
    {
        FakeTimeProvider time = new();
        GapWatch watch = new(time);
        var path = TimeSpan.FromMilliseconds(roundTrip);

        Assert.IsFalse(watch.HasOutlasted(gap: true, path));
        time.Advance(TimeSpan.FromMilliseconds(patience - 1));
        Assert.IsFalse(watch.HasOutlasted(gap: true, path));
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.IsTrue(watch.HasOutlasted(gap: true, path));
        Assert.IsFalse(watch.HasOutlasted(gap: true, path), "timed anew after asking");
    }

    [TestMethod]
    public void FilledGap_IsForgotten()
    {
        FakeTimeProvider time = new();
        GapWatch watch = new(time);
        TimeSpan path = TimeSpan.Zero;

        Assert.IsFalse(watch.HasOutlasted(gap: true, path));
        time.Advance(TimeSpan.FromMilliseconds(90));
        Assert.IsFalse(watch.HasOutlasted(gap: false, path));
        Assert.IsFalse(watch.HasOutlasted(gap: true, path));
        time.Advance(TimeSpan.FromMilliseconds(90));
        Assert.IsFalse(watch.HasOutlasted(gap: true, path));
    }
}
