using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Congestion;

/// <summary>
/// DSCP marking of media (RFC 8837): each packet is marked by what it carries, at the priority the options give,
/// beside its ECN codepoint. STUN, DTLS and RTCP stay unmarked. A network may drop marked packets (RFC 8835
/// section 4.2): when the media timeout trips while media is marked, marking stops for the rest of the connection,
/// so a path that works unmarked keeps working.
/// </summary>
/// <param name="priority">The priority.</param>
/// <param name="logger">Logging.</param>
internal sealed partial class DiffServMarking(NetworkPriority priority, ILogger logger)
{
    private volatile bool _dropped;

    /// <summary>The marking of a packet.</summary>
    /// <param name="traffic">Its class.</param>
    /// <param name="ecn">Its ECN codepoint.</param>
    /// <returns>The marking.</returns>
    public IpMarking For(TrafficClass traffic, EcnCodepoint ecn) =>
        new(_dropped ? DiffServCodepoint.Default : IpMarking.DiffServFor(traffic, priority), ecn);

    /// <summary>Stops marking when media timed out while marked.</summary>
    /// <param name="change">The breaker's new state.</param>
    public void OnBreaker(CircuitBreakerChange change)
    {
        if (
            change is { State: CircuitBreakerState.Open, Reason: CircuitBreakerReason.MediaTimeout }
            && !_dropped
            && priority is not NetworkPriority.Low
        )
        {
            _dropped = true;
            LogDropped(logger);
        }
    }

    [LoggerMessage(
        EventId = 1192,
        Level = LogLevel.Warning,
        Message = "Media timed out while marked; sending unmarked from now on (RFC 8835 section 4.2)"
    )]
    private static partial void LogDropped(ILogger logger);
}
