namespace Agash.StreamTransport.Adaptation;

/// <summary>Tunables for a <see cref="CircuitBreaker"/>, defaulting to RFC 8083's values.</summary>
public sealed class CircuitBreakerOptions
{
    /// <summary>
    /// Gets or sets the deterministic reporting interval Td, at least the five seconds of RFC 3550's minimum; feedback
    /// silent for three of these trips the breaker.
    /// </summary>
    public TimeSpan ReportingInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Gets or sets the receiver's reception-report interval Tdr, about a second here.</summary>
    public TimeSpan ReceiverReportInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Gets or sets the time a group of pictures spans (G times Tf), the keyframe interval.</summary>
    public TimeSpan GroupOfPictures { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Gets or sets consecutive reports showing no progress that trip the media timeout (k, RECOMMENDED 5).</summary>
    public int MediaTimeoutReports { get; set; } = 5;

    /// <summary>
    /// Gets or sets a value indicating whether the congestion breaker uses the full TCP throughput equation rather than the simplified one
    /// RFC 8083 recommends; the full one reacts earlier, which measurements found better balanced on LTE.
    /// </summary>
    public bool FullThroughputEquation { get; set; }
}
