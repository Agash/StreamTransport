using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc;

/// <summary>
/// A snapshot of transport link health: loss, RTT, and the controller's
/// rate estimate, aggregated so the mobility layer / a host UI can reason about one signal. Jitter and pacer
/// backlog are additional inputs that can join this as they are surfaced.
/// </summary>
/// <param name="LossRate">Fraction of packets reported lost over the recent window (0..1, EWMA).</param>
/// <param name="SmoothedRttMicros">Smoothed RTT in microseconds.</param>
/// <param name="BaseRttMicros">Minimum observed RTT in microseconds (propagation floor).</param>
/// <param name="TargetBitrateBps">The current congestion-controlled target bitrate.</param>
/// <param name="PacingRateBps">The current pacing rate.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct TransportHealthMetrics(
    double LossRate,
    long SmoothedRttMicros,
    long BaseRttMicros,
    long TargetBitrateBps,
    long PacingRateBps
)
{
    /// <summary>Gets the queue-delay (bufferbloat) estimate: smoothed RTT above the propagation floor, in microseconds.</summary>
    public long QueueDelayMicros =>
        BaseRttMicros > 0 && SmoothedRttMicros > BaseRttMicros
            ? SmoothedRttMicros - BaseRttMicros
            : 0;
}
