namespace Agash.StreamTransport.Media.Tests;

[TestClass]
public sealed class MediaClockTests
{
    // A thread that loses its processor between the two clocks must not map every later time wrong.
    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(3)]
    public void ReadWithWallTime_PausedBetweenTheReads_StillReadsOneInstant(int pauses)
    {
        PausingTime time = new(pauses);

        (MediaTime media, DateTimeOffset wall) = new MediaClock(time).ReadWithWallTime();

        Assert.AreEqual(wall - PausingTime.Start, media - MediaTime.Zero);
    }

    // Both clocks on one time, which jumps 30 ms after each of the first readings of the wall clock.
    private sealed class PausingTime(int pauses) : TimeProvider
    {
        public static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        private int _pauses = pauses;
        private TimeSpan _now = TimeSpan.FromSeconds(1);

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _now.Ticks;

        public override DateTimeOffset GetUtcNow()
        {
            DateTimeOffset wall = Start + _now;
            if (_pauses > 0)
            {
                _pauses--;
                _now += TimeSpan.FromMilliseconds(30);
            }

            return wall;
        }
    }
}
