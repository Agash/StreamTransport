namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>An RFC 8888 per-SSRC report block: the metrics for a run of sequence numbers from <see cref="BeginSequence"/>.</summary>
/// <remarks>
/// <see cref="Metrics"/> is a slice of the <see cref="CcfbMetricStore"/> the block was built or parsed into,
/// valid until that store is cleared.
/// </remarks>
internal readonly record struct CcfbStreamReport(
    uint Ssrc,
    ushort BeginSequence,
    ReadOnlyMemory<CcfbMetric> Metrics
);
