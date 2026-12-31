using Agash.StreamTransport.Adaptation;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// Plans how loss is repaired, from the path and what was sent since the last plan: whether NACKs are answered, and
/// how many packets an FEC repair covers.
/// </summary>
/// <param name="options">The policy's options and the receiver's playout budget.</param>
/// <param name="clock">The connection's clock.</param>
/// <param name="fec">FEC, whose group size it sets.</param>
/// <param name="retransmitter">Retransmission, which it turns on and off.</param>
/// <param name="logger">Logging.</param>
internal sealed partial class RecoveryPlanner(
    PeerConnectionOptions options,
    ConnectionClock clock,
    FecProtector fec,
    Retransmitter retransmitter,
    ILogger logger
)
{
    private static readonly TimeSpan _interval = TimeSpan.FromMilliseconds(500);

    // Timer callbacks may overlap.
    private readonly Lock _gate = new();
    private readonly RecoveryPolicy _policy = new(options.Recovery);
    private TimeSpan _plannedAt;

    /// <summary>Plans anew when it is time.</summary>
    /// <param name="estimate">The controller's estimate.</param>
    /// <param name="lossRate">The loss rate.</param>
    public void OnTick(CapacityEstimate estimate, double lossRate)
    {
        lock (_gate)
        {
            TimeSpan now = clock.Now;
            if (!fec.IsActive || now - _plannedAt < _interval)
            {
                return;
            }

            double seconds = (now - _plannedAt).TotalSeconds;
            _plannedAt = now;
            (long packets, long frames) = fec.TakeCounts();
            if (frames == 0)
            {
                return;
            }

            RecoveryPlan plan = _policy.Plan(
                new RecoveryInputs(
                    lossRate,
                    estimate.SmoothedRoundTrip,
                    estimate.TargetBitsPerSecond,
                    frames / seconds,
                    (double)packets / frames,
                    options.PlayoutBudget,
                    fec.Window
                )
            );
            retransmitter.Enabled = plan.Retransmit;
            if (fec.SetGroupSize(plan.FecGroupSize))
            {
                LogPlan(logger, plan.FecGroupSize, lossRate, estimate.SmoothedRoundTrip);
            }
        }
    }

    [LoggerMessage(
        EventId = 1105,
        Level = LogLevel.Debug,
        Message = "Loss repair: FEC group {Group} (0 is off) at loss {Loss:P1}, round trip {RoundTrip}"
    )]
    private static partial void LogPlan(ILogger logger, int group, double loss, TimeSpan roundTrip);
}
