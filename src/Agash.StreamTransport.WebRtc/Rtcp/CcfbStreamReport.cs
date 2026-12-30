using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>An RFC 8888 per-SSRC report block: the metrics for a run of sequence numbers from <see cref="BeginSequence"/>.</summary>
/// <remarks>
/// <see cref="Metrics"/> is a slice of the <see cref="CcfbMetricStore"/> the block was built or parsed into,
/// valid until that store is cleared.
/// </remarks>
public readonly record struct CcfbStreamReport(
    uint Ssrc,
    ushort BeginSequence,
    ReadOnlyMemory<CcfbMetric> Metrics
);
