namespace Agash.StreamTransport.Codecs.FFmpeg.Tests;

// Frames are 1/60 s apart, and the encoder starts at 4 Mbit/s.
[TestClass]
public sealed class EncoderRateTests
{
    private const int FramesPerSecond = 60;
    private const long Start = 4_000_000;

    [TestMethod]
    public void Next_TargetWobbles_ChangesAtMostOnceASecond()
    {
        EncoderRate rate = new(Start);
        Random random = new(1);

        int changes = Run(rate, 0, 600, _ => (long)(Start * (0.95 + (0.1 * random.NextDouble()))));

        Assert.IsLessThanOrEqualTo(10, changes);
    }

    [TestMethod]
    public void Next_ClearFall_IsGivenAtOnce()
    {
        EncoderRate rate = new(Start);
        _ = Run(rate, 0, 10, static _ => Start);

        Assert.AreEqual(3_000_000, rate.Next(Time(10), 3_000_000));
        Assert.AreEqual(2_000_000, rate.Next(Time(11), 2_000_000));
    }

    [TestMethod]
    public void Next_ClearRise_WaitsThirtyFrames()
    {
        EncoderRate rate = new(Start);
        _ = Run(rate, 0, 10, static _ => Start);
        Assert.AreEqual(3_000_000, rate.Next(Time(10), 3_000_000));

        for (int i = 11; i < 40; i++)
        {
            Assert.IsNull(rate.Next(Time(i), Start), $"Frame {i}.");
        }

        Assert.AreEqual(Start, rate.Next(Time(40), Start));
    }

    [TestMethod]
    public void Next_RateDoubles_IsGivenAtOnce()
    {
        EncoderRate rate = new(Start);
        _ = Run(rate, 0, 10, static _ => Start);

        Assert.AreEqual(100_000, rate.Next(Time(10), 100_000));
        Assert.AreEqual(2_000_000, rate.Next(Time(11), 2_000_000));
    }

    [TestMethod]
    public void Next_SmallChangeThatStays_IsGivenAtTheNextReview()
    {
        EncoderRate rate = new(Start);

        int changes = Run(rate, 0, 59, static _ => 3_800_000);

        Assert.AreEqual(0, changes);
        Assert.AreEqual(3_800_000, FirstChange(rate, 59, 10, 3_800_000));
    }

    // The encoder sends 1.5 times what it is asked for.
    [TestMethod]
    public void Next_EncoderSendsTooMuch_IsAskedForLessUntilItKeepsToTheTarget()
    {
        EncoderRate rate = new(Start);
        long given = Start;
        long sent = 0;
        for (int i = 0; i < 600; i++)
        {
            given = rate.Next(Time(i), Start) ?? given;
            int bytes = (int)(given * 1.5 / 8 / FramesPerSecond);
            rate.OnOutput(bytes);
            sent += i >= 300 ? bytes * 8L : 0;
        }

        Assert.AreEqual(1, sent / 5.0 / Start, 0.06);
    }

    // A still picture needs far less than the rate; that is no reason to ask for more than the target.
    [TestMethod]
    public void Next_EncoderSendsLittle_IsNeverAskedForMoreThanTheTarget()
    {
        EncoderRate rate = new(Start);

        for (int i = 0; i < 600; i++)
        {
            Assert.IsNull(rate.Next(Time(i), Start), $"Frame {i}.");
            rate.OnOutput(100);
        }
    }

    private static int Run(EncoderRate rate, int first, int count, Func<int, long> target)
    {
        int changes = 0;
        long given = Start;
        for (int i = first; i < first + count; i++)
        {
            if (rate.Next(Time(i), target(i)) is { } next)
            {
                changes++;
                given = next;
            }

            rate.OnOutput((int)(given / 8 / FramesPerSecond));
        }

        return changes;
    }

    private static long? FirstChange(EncoderRate rate, int first, int count, long target)
    {
        for (int i = first; i < first + count; i++)
        {
            if (rate.Next(Time(i), target) is { } next)
            {
                return next;
            }
        }

        return null;
    }

    private static TimeSpan Time(int frame) =>
        TimeSpan.FromTicks(frame * TimeSpan.TicksPerSecond / FramesPerSecond);
}
