using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>Counters and estimates of a transport, for telemetry.</summary>
/// <param name="Capacity">The path's capacity as the congestion controller sees it.</param>
/// <param name="LossRate">The fraction of packets lost recently, 0 to 1.</param>
/// <param name="PacketsSent">Media packets sent.</param>
/// <param name="RetransmissionsSent">Packets sent again because the receiver missed them.</param>
/// <param name="RetransmissionsRequested">Packets this side asked the sender for again.</param>
/// <param name="Recovered">Lost packets recovered on receipt.</param>
/// <param name="KeyframeRequestsSent">Keyframe requests sent to the peer.</param>
/// <param name="CircuitBreaker">Whether media flows.</param>
/// <param name="SenderClockOffset">
/// This side's wall clock less the peer's, as estimated from the peer's sender reports and the round trip;
/// null before the first report. It places the peer's capture times on this side's clock.
/// </param>
public readonly record struct TransportStatistics(
    CapacityEstimate Capacity,
    double LossRate,
    long PacketsSent,
    long RetransmissionsSent,
    long RetransmissionsRequested,
    long Recovered,
    long KeyframeRequestsSent,
    CircuitBreakerState CircuitBreaker,
    TimeSpan? SenderClockOffset
);
