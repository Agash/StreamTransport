using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>Timestamps go through FFmpeg on the RTP video clock.</summary>
internal static class CodecTime
{
    /// <summary>The ticks of a second.</summary>
    public const int TicksPerSecond = 90_000;

    /// <summary>Gets the clock's time base.</summary>
    public static FF.Rational Base { get; } = new(1, TicksPerSecond);

    /// <summary>A media time on the clock.</summary>
    /// <param name="time">The time.</param>
    /// <returns>The timestamp.</returns>
    public static long ToPts(MediaTime time) =>
        (long)((Int128)time.Nanoseconds * TicksPerSecond / 1_000_000_000);

    /// <summary>A timestamp as a media time.</summary>
    /// <param name="pts">The timestamp.</param>
    /// <returns>The time.</returns>
    public static MediaTime ToMediaTime(long pts) =>
        new((long)((Int128)pts * 1_000_000_000 / TicksPerSecond));

    /// <summary>A timestamp, or the difference of two, as a time span.</summary>
    /// <param name="pts">The timestamp.</param>
    /// <returns>The span.</returns>
    public static TimeSpan ToTimeSpan(long pts) =>
        TimeSpan.FromSeconds(pts / (double)TicksPerSecond);
}
