namespace Agash.StreamTransport.Media;

/// <summary>The monotonic media clock, over a <see cref="System.TimeProvider"/> so tests can drive it.</summary>
/// <param name="timeProvider">The time source; the system's when null.</param>
public sealed class MediaClock(TimeProvider? timeProvider = null)
{
    /// <summary>Gets the clock over the system's time.</summary>
    public static MediaClock System { get; } = new();

    /// <summary>Gets the time source.</summary>
    public TimeProvider TimeProvider { get; } = timeProvider ?? TimeProvider.System;

    /// <summary>Gets the current media time.</summary>
    public MediaTime Now =>
        MediaTime.FromTimestamp(TimeProvider.GetTimestamp(), TimeProvider.TimestampFrequency);

    /// <summary>Reads the media clock and the wall clock at the same instant, to map times of one to the other.</summary>
    /// <returns>The media time, and the wall time at it.</returns>
    /// <remarks>
    /// Read one after the other, a thread that loses its processor in between maps every time wrong by that pause. The
    /// wall clock is therefore read between two media times, again while they are far apart.
    /// </remarks>
    public (MediaTime Time, DateTimeOffset Wall) ReadWithWallTime()
    {
        const int Attempts = 10;
        var close = TimeSpan.FromMicroseconds(20);
        (MediaTime Time, DateTimeOffset Wall) best = default;
        TimeSpan narrowest = TimeSpan.MaxValue;
        for (int i = 0; i < Attempts && narrowest > close; i++)
        {
            MediaTime before = Now;
            DateTimeOffset wall = TimeProvider.GetUtcNow();
            TimeSpan apart = Now - before;
            if (apart < narrowest)
            {
                narrowest = apart;
                best = (before + (apart / 2), wall);
            }
        }

        return best;
    }
}
