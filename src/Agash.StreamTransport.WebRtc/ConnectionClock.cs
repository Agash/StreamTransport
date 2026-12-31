using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.WebRtc;

/// <summary>
/// A connection's time: a monotonic clock counted from its creation, and the wall clock read once then and
/// advanced by the monotonic one, so the NTP times in reports never jump with wall-clock corrections
/// (RFC 3550 section 4). Sender reports and congestion feedback share it (RFC 8888 section 3.1).
/// </summary>
internal sealed class ConnectionClock
{
    private readonly MediaClock _clock;
    private readonly MediaTime _origin;
    private readonly ulong _ntpOrigin;

    /// <summary>Initializes a new instance of the <see cref="ConnectionClock"/> class, counting from now.</summary>
    /// <param name="time">The provider behind the clock.</param>
    public ConnectionClock(TimeProvider time)
    {
        _clock = new MediaClock(time);
        (_origin, DateTimeOffset wall) = _clock.ReadWithWallTime();
        _ntpOrigin = NtpTime.From(wall).Value;
    }

    /// <summary>Gets the provider behind the clock, for timers.</summary>
    public TimeProvider Time => _clock.TimeProvider;

    /// <summary>Gets the time since the connection was made.</summary>
    public TimeSpan Now => _clock.Now - _origin;

    /// <summary>Gets the microseconds since the connection was made.</summary>
    public long Micros => Now.Ticks / TimeSpan.TicksPerMicrosecond;

    /// <summary>Gets the wall clock now, as an NTP timestamp.</summary>
    public ulong NtpNow => NtpAt(Micros);

    /// <summary>The time between two NTP timestamps.</summary>
    /// <param name="from">The earlier.</param>
    /// <param name="to">The later.</param>
    /// <returns>The difference; negative when <paramref name="to"/> is earlier.</returns>
    public static TimeSpan NtpDifference(ulong from, ulong to) =>
        TimeSpan.FromTicks((long)(((Int128)(long)(to - from) * TimeSpan.TicksPerSecond) >> 32));

    /// <summary>The NTP time at a point on the monotonic clock.</summary>
    /// <param name="micros">Microseconds since the connection was made.</param>
    /// <returns>The NTP timestamp.</returns>
    public ulong NtpAt(long micros) =>
        _ntpOrigin
        + ((ulong)(micros / 1_000_000) << 32)
        + (((ulong)(micros % 1_000_000) << 32) / 1_000_000);
}
