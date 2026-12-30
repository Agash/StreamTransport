namespace Agash.StreamTransport.Adaptation;

/// <summary>Whether a <see cref="CircuitBreaker"/> lets media through.</summary>
public enum CircuitBreakerState
{
    /// <summary>Media flows at whatever the congestion controller allows.</summary>
    Closed,

    /// <summary>
    /// Congestion persisted: media is held to a tenth of the rate that tripped it, to see whether that
    /// resolves it (RFC 8083 section 4.3).
    /// </summary>
    Reduced,

    /// <summary>Transmission has ceased until the application resumes it (RFC 8083 section 4.5).</summary>
    Open,
}
