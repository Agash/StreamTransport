namespace Agash.StreamTransport.Media;

/// <summary>
/// A point on the monotonic media clock, in nanoseconds. Every capture time, presentation time and
/// deadline in StreamTransport is one, so audio and video line up without converting between clocks.
/// </summary>
/// <remarks>
/// Conversions from a platform timestamp go through 128-bit arithmetic: multiplying a tick count by a
/// billion overflows 64 bits after about 2.56 hours on hosts whose timestamp ticks are nanoseconds.
/// </remarks>
/// <param name="Nanoseconds">Nanoseconds on the monotonic clock.</param>
public readonly record struct MediaTime(long Nanoseconds) : IComparable<MediaTime>
{
    private const long NanosecondsPerSecond = 1_000_000_000;

    /// <summary>Gets the clock's origin.</summary>
    public static MediaTime Zero => default;

    /// <summary>A later time.</summary>
    /// <param name="time">The time.</param>
    /// <param name="duration">How much later.</param>
    /// <returns>The sum.</returns>
    public static MediaTime operator +(MediaTime time, TimeSpan duration) =>
        new(time.Nanoseconds + FromTimeSpan(duration).Nanoseconds);

    /// <summary>An earlier time.</summary>
    /// <param name="time">The time.</param>
    /// <param name="duration">How much earlier.</param>
    /// <returns>The difference.</returns>
    public static MediaTime operator -(MediaTime time, TimeSpan duration) =>
        new(time.Nanoseconds - FromTimeSpan(duration).Nanoseconds);

    /// <summary>The span between two times.</summary>
    /// <param name="later">The later time.</param>
    /// <param name="earlier">The earlier time.</param>
    /// <returns>The span, negative when <paramref name="later"/> is earlier.</returns>
    public static TimeSpan operator -(MediaTime later, MediaTime earlier) =>
        TimeSpan.FromTicks(
            (later.Nanoseconds - earlier.Nanoseconds)
                / (NanosecondsPerSecond / TimeSpan.TicksPerSecond)
        );

    /// <summary>Whether one time is before another.</summary>
    /// <param name="left">The first time.</param>
    /// <param name="right">The second time.</param>
    /// <returns>Whether <paramref name="left"/> is earlier.</returns>
    public static bool operator <(MediaTime left, MediaTime right) =>
        left.Nanoseconds < right.Nanoseconds;

    /// <summary>Whether one time is after another.</summary>
    /// <param name="left">The first time.</param>
    /// <param name="right">The second time.</param>
    /// <returns>Whether <paramref name="left"/> is later.</returns>
    public static bool operator >(MediaTime left, MediaTime right) =>
        left.Nanoseconds > right.Nanoseconds;

    /// <summary>Whether one time is at or before another.</summary>
    /// <param name="left">The first time.</param>
    /// <param name="right">The second time.</param>
    /// <returns>Whether <paramref name="left"/> is not later.</returns>
    public static bool operator <=(MediaTime left, MediaTime right) =>
        left.Nanoseconds <= right.Nanoseconds;

    /// <summary>Whether one time is at or after another.</summary>
    /// <param name="left">The first time.</param>
    /// <param name="right">The second time.</param>
    /// <returns>Whether <paramref name="left"/> is not earlier.</returns>
    public static bool operator >=(MediaTime left, MediaTime right) =>
        left.Nanoseconds >= right.Nanoseconds;

    /// <summary>A <see cref="TimeProvider"/> timestamp as media time.</summary>
    /// <param name="timestamp">The timestamp, in ticks of <paramref name="frequency"/>.</param>
    /// <param name="frequency">Ticks per second.</param>
    /// <returns>The media time.</returns>
    public static MediaTime FromTimestamp(long timestamp, long frequency)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frequency);
        return new MediaTime((long)((Int128)timestamp * NanosecondsPerSecond / frequency));
    }

    /// <summary>A duration as nanoseconds.</summary>
    /// <param name="duration">The duration.</param>
    /// <returns>The equivalent offset from <see cref="Zero"/>.</returns>
    public static MediaTime FromTimeSpan(TimeSpan duration) =>
        new(duration.Ticks * (NanosecondsPerSecond / TimeSpan.TicksPerSecond));

    /// <summary>This time as a duration from <see cref="Zero"/>, to the 100 ns resolution of <see cref="TimeSpan"/>.</summary>
    /// <returns>The duration.</returns>
    public TimeSpan ToTimeSpan() =>
        TimeSpan.FromTicks(Nanoseconds / (NanosecondsPerSecond / TimeSpan.TicksPerSecond));

    /// <summary>A later time.</summary>
    /// <param name="duration">How much later.</param>
    /// <returns>The sum.</returns>
    public MediaTime Add(TimeSpan duration) => this + duration;

    /// <summary>An earlier time.</summary>
    /// <param name="duration">How much earlier.</param>
    /// <returns>The difference.</returns>
    public MediaTime Subtract(TimeSpan duration) => this - duration;

    /// <summary>The span since another time.</summary>
    /// <param name="earlier">The earlier time.</param>
    /// <returns>The span, negative when <paramref name="earlier"/> is later.</returns>
    public TimeSpan Subtract(MediaTime earlier) => this - earlier;

    /// <inheritdoc/>
    public int CompareTo(MediaTime other) => Nanoseconds.CompareTo(other.Nanoseconds);
}
