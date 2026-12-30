using Agash.StreamTransport.WebRtc.Transport;

namespace Agash.StreamTransport.WebRtc.Tests;

[TestClass]
public sealed class LateVideoTests
{
    private static readonly TimeSpan _frame = TimeSpan.FromMilliseconds(20);

    [TestMethod]
    public void VideoLeavingInTime_IsSent()
    {
        LateVideo late = new();
        for (int i = 0; i < 100; i++)
        {
            Assert.AreEqual(
                LateVideoStep.Send,
                late.Next(i % 50 == 0, 1000, LateVideo.Limit, i * 1000, i * _frame)
            );
        }
    }

    // Nothing leaves for five seconds: what waits when the path is back is never older than the limit and
    // the time the keyframe takes.
    [TestMethod]
    public void StoppedPath_KeepsNothingOlderThanTheLimit()
    {
        LateVideo late = new();
        TimeSpan? oldest = null;
        bool keyframe = false;
        int requests = 0;
        TimeSpan longest = TimeSpan.Zero;
        for (TimeSpan now = _frame; now < TimeSpan.FromSeconds(5); now += _frame)
        {
            TimeSpan waited = oldest is { } since ? now - since : TimeSpan.Zero;
            longest = waited > longest ? waited : longest;
            LateVideoStep step = late.Next(keyframe, 1000, waited, 0, now);
            keyframe = step == LateVideoStep.SkipAndRequestKeyframe;
            requests += keyframe ? 1 : 0;
            oldest = step switch
            {
                LateVideoStep.Replace => now,
                LateVideoStep.Send => oldest ?? now,
                _ => oldest,
            };
        }

        Assert.IsLessThanOrEqualTo(LateVideo.Limit + (2 * _frame), longest);
        Assert.IsGreaterThan(5, requests);
        Assert.IsLessThanOrEqualTo(10, requests);
    }

    // A keyframe that takes two seconds on a slow path arrives; it is not replaced again and again.
    [TestMethod]
    public void SlowKeyframe_IsLeftToFinish()
    {
        LateVideo late = new();
        var start = TimeSpan.FromSeconds(1);
        TimeSpan waited = LateVideo.Limit + _frame;
        Assert.AreEqual(
            LateVideoStep.SkipAndRequestKeyframe,
            late.Next(keyframe: false, 1000, waited, 0, start)
        );
        Assert.AreEqual(LateVideoStep.Skip, late.Next(keyframe: false, 1000, waited, 0, start));
        Assert.AreEqual(
            LateVideoStep.Replace,
            late.Next(keyframe: true, 100_000, waited, 0, start)
        );

        for (int i = 1; i < 100; i++)
        {
            Assert.AreEqual(
                LateVideoStep.Send,
                late.Next(keyframe: false, 1000, i * _frame, i * 1000, start + (i * _frame))
            );
        }

        Assert.AreEqual(
            LateVideoStep.SkipAndRequestKeyframe,
            late.Next(keyframe: false, 1000, waited, 100_000, start + (100 * _frame)),
            "what waits behind it is late"
        );
    }

    [TestMethod]
    public void KeyframeThatStopsLeaving_IsReplaced()
    {
        LateVideo late = new();
        TimeSpan waited = LateVideo.Limit + _frame;
        _ = late.Next(keyframe: true, 100_000, waited, 0, TimeSpan.Zero);
        Assert.AreEqual(
            LateVideoStep.Send,
            late.Next(keyframe: false, 1000, waited, 1000, LateVideo.Limit / 2)
        );
        Assert.AreEqual(
            LateVideoStep.SkipAndRequestKeyframe,
            late.Next(keyframe: false, 1000, waited, 1000, LateVideo.Limit * 2)
        );
    }
}
