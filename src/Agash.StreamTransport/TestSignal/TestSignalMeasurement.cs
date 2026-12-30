using System.Buffers;
using System.Numerics.Tensors;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.TestSignal;

/// <summary>What a <see cref="TestSignalAnalyzer"/> has measured.</summary>
/// <param name="Pairs">Flashes matched with their clicks.</param>
/// <param name="MeanOffset">Mean of click minus flash at the outputs: positive when audio lags video.</param>
/// <param name="MinOffset">The smallest offset.</param>
/// <param name="MaxOffset">The largest offset.</param>
/// <param name="Frames">Video frames whose barcode was read.</param>
/// <param name="MeanLatency">Mean of the receiver's wall time minus the barcode's, at the video output.</param>
/// <param name="MinLatency">The smallest latency.</param>
/// <param name="MaxLatency">The largest latency.</param>
/// <param name="Unreadable">
/// Video frames with no barcode, or one further than <see cref="TestSignalAnalyzer.MaxLatency"/> from the
/// receiver's clock: a picture that is not the test signal, or a clock that is not synchronised.
/// </param>
/// <param name="WithAlpha">
/// Video frames whose alpha arrived as the signal was drawn; 0 unless
/// <see cref="TestSignalAnalyzer.MeasuresAlpha"/> is set.
/// </param>
public readonly record struct TestSignalMeasurement(
    int Pairs,
    TimeSpan MeanOffset,
    TimeSpan MinOffset,
    TimeSpan MaxOffset,
    int Frames,
    TimeSpan MeanLatency,
    TimeSpan MinLatency,
    TimeSpan MaxLatency,
    int Unreadable,
    int WithAlpha
)
{
    /// <inheritdoc/>
    public override string ToString() =>
        FormattableString.Invariant(
            $"A/V offset {MeanOffset.TotalMilliseconds:0.0} ms ({MinOffset.TotalMilliseconds:0.0} to {MaxOffset.TotalMilliseconds:0.0}) over {Pairs} clicks; latency {MeanLatency.TotalMilliseconds:0.0} ms ({MinLatency.TotalMilliseconds:0.0} to {MaxLatency.TotalMilliseconds:0.0}) over {Frames} frames{(Unreadable > 0 ? $", {Unreadable} frames without a readable barcode" : "")}{(WithAlpha > 0 ? $", {WithAlpha} with their alpha" : "")}"
        );
}
