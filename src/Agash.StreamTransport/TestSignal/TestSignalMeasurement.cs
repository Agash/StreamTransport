using System.Globalization;
using System.Runtime.InteropServices;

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
/// <param name="MaxLatencyAt">When the largest latency was measured; null without one.</param>
/// <param name="SettledMaxLatency">
/// The largest latency from <see cref="TestSignalAnalyzer.StartUp"/> after the first frame on; zero before that.
/// </param>
/// <param name="SettledMaxLatencyAt">When that one was measured; null without one.</param>
/// <param name="Unreadable">
/// Video frames with no barcode, or one further than <see cref="TestSignalAnalyzer.MaxLatency"/> from the
/// receiver's clock: a picture that is not the test signal, or a clock that is not synchronised.
/// </param>
/// <param name="WithAlpha">
/// Video frames whose alpha arrived as the signal was drawn; 0 unless
/// <see cref="TestSignalAnalyzer.MeasuresAlpha"/> is set.
/// </param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct TestSignalMeasurement(
    int Pairs,
    TimeSpan MeanOffset,
    TimeSpan MinOffset,
    TimeSpan MaxOffset,
    int Frames,
    TimeSpan MeanLatency,
    TimeSpan MinLatency,
    TimeSpan MaxLatency,
    DateTimeOffset? MaxLatencyAt,
    TimeSpan SettledMaxLatency,
    DateTimeOffset? SettledMaxLatencyAt,
    int Unreadable,
    int WithAlpha
)
{
    /// <inheritdoc/>
    public override string ToString() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"A/V offset {MeanOffset.TotalMilliseconds:0.0} ms ({MinOffset.TotalMilliseconds:0.0} to {MaxOffset.TotalMilliseconds:0.0}) over {Pairs} clicks; latency {MeanLatency.TotalMilliseconds:0.0} ms ({MinLatency.TotalMilliseconds:0.0} to {MaxLatency.TotalMilliseconds:0.0}) over {Frames} frames{Peaks()}{(Unreadable > 0 ? $", {Unreadable} frames without a readable barcode" : "")}{(WithAlpha > 0 ? $", {WithAlpha} with their alpha" : "")}"
        );

    private string Peaks()
    {
        if (MaxLatencyAt is not { } peak)
        {
            return "";
        }

        return SettledMaxLatencyAt is not { } settled
            ? string.Create(CultureInfo.InvariantCulture, $", slowest at {peak:HH:mm:ss.fff}")
            : string.Create(
                CultureInfo.InvariantCulture,
                $", slowest at {peak:HH:mm:ss.fff}, once started {SettledMaxLatency.TotalMilliseconds:0.0} ms at {settled:HH:mm:ss.fff}"
            );
    }
}
