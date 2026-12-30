using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>
/// When a frame was made, with what kind of time that is. A capture time and a time the frame was
/// merely observed are both media time, but only the first can be trusted for lip sync.
/// </summary>
/// <param name="Time">The time.</param>
/// <param name="Kind">Whether it is a capture or an observation time.</param>
/// <param name="ProducerLatency">
/// How long the producer said the media took to reach it before <see cref="Time"/>; zero when it said
/// nothing.
/// </param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct MediaTimestamp(
    MediaTime Time,
    TimestampKind Kind,
    TimeSpan ProducerLatency = default
)
{
    /// <summary>Gets when the media was made, as best known: the time less the producer's reported latency.</summary>
    public MediaTime Origin => Time - ProducerLatency;

    /// <summary>A capture time.</summary>
    /// <param name="time">The time.</param>
    /// <returns>The timestamp.</returns>
    public static MediaTimestamp Captured(MediaTime time) => new(time, TimestampKind.Capture);

    /// <summary>An observation time.</summary>
    /// <param name="time">The time.</param>
    /// <returns>The timestamp.</returns>
    public static MediaTimestamp Observed(MediaTime time) => new(time, TimestampKind.Observation);
}
