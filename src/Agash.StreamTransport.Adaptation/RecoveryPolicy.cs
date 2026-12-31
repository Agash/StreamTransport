namespace Agash.StreamTransport.Adaptation;

/// <summary>
/// Decides a sender's loss repair from the path and the media, as libwebrtc's hybrid NACK/FEC does:
/// retransmission alone on a short round trip, FEC with retransmission of what it leaves otherwise, no FEC
/// for small frames on a moderate round trip, and a repair spanning at most about two round trips of frames.
/// The group size is derived from the loss: the largest group whose chance of losing two or more packets,
/// which one XOR repair cannot recover, stays under the target. Retransmission stays on throughout; FEC
/// repairs without the round trip, retransmission repairs the rest when the playout buffer allows.
/// </summary>
/// <param name="options">The tunables; the defaults when null.</param>
public sealed class RecoveryPolicy(RecoveryPolicyOptions? options = null)
{
    private readonly RecoveryPolicyOptions _options = options ?? new RecoveryPolicyOptions();

    /// <summary>The repair for these conditions.</summary>
    /// <param name="inputs">The path and the media.</param>
    /// <returns>The plan.</returns>
    public RecoveryPlan Plan(in RecoveryInputs inputs)
    {
        // A retransmission arrives about a round trip and a half after the loss: the NACK's way back, the
        // repair's way out, and the receiver's wait to notice the gap.
        bool retransmit = inputs.PlayoutBudget is not { } budget || inputs.RoundTrip * 1.5 < budget;
        double loss = Math.Clamp(inputs.LossFraction, 0, 1);
        if (loss <= 0)
        {
            return new RecoveryPlan(0, retransmit);
        }

        double fps = Math.Max(1, inputs.FramesPerSecond);
        double bytesPerFrame = inputs.BitsPerSecond / 8.0 / fps;
        if (
            retransmit
            && (
                inputs.RoundTrip < _options.RetransmitOnlyRoundTrip
                || (
                    bytesPerFrame < _options.MinimumBytesPerFrame
                    && inputs.RoundTrip < _options.SmallFrameRoundTrip
                )
            )
        )
        {
            return new RecoveryPlan(0, Retransmit: true);
        }

        int mostFrames = _options.MaximumFramesSpanned;
        if (inputs.RepairWindow is { } window)
        {
            mostFrames = Math.Clamp((int)(fps * window.TotalSeconds), 1, mostFrames);
        }

        int frames = Math.Clamp(
            (int)Math.Round(2 * fps * inputs.RoundTrip.TotalSeconds, MidpointRounding.ToEven),
            1,
            mostFrames
        );
        int span = Math.Clamp(
            (int)Math.Floor(frames * Math.Max(1, inputs.PacketsPerFrame)),
            2,
            _options.MaximumGroupSize
        );

        // At most half the media rate in repairs: two packets per repair is as dense as it gets.
        int group = 2;
        for (int n = span; n >= 2; n--)
        {
            if (Unrecoverable(loss, n + 1) <= _options.TargetUnrecoverable)
            {
                group = n;
                break;
            }
        }

        return new RecoveryPlan(group, retransmit);
    }

    // The chance that two or more of m packets are lost, each independently with probability p.
    internal static double Unrecoverable(double p, int m) =>
        1 - Math.Pow(1 - p, m) - (m * p * Math.Pow(1 - p, m - 1));
}
