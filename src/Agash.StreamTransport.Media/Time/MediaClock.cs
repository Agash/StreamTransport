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
}
