namespace Agash.StreamTransport.Media;

/// <summary>A media clock rate: samples or ticks per second.</summary>
/// <param name="Hertz">Ticks per second.</param>
public readonly record struct ClockRate(int Hertz)
{
    /// <summary>The ticks in a span of time, rounded down.</summary>
    /// <param name="duration">The span.</param>
    /// <returns>The ticks.</returns>
    public long ToTicks(TimeSpan duration) =>
        (long)((Int128)duration.Ticks * Hertz / TimeSpan.TicksPerSecond);

    /// <summary>The time a number of ticks spans.</summary>
    /// <param name="ticks">The ticks.</param>
    /// <returns>The span.</returns>
    public TimeSpan ToTimeSpan(long ticks) =>
        TimeSpan.FromTicks((long)((Int128)ticks * TimeSpan.TicksPerSecond / Hertz));
}
