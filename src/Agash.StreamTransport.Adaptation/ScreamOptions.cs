namespace Agash.StreamTransport.Adaptation;

/// <summary>
/// Tunables for <see cref="ScreamCongestionController"/>: SCReAMv2's constants
/// (draft-ietf-ccwg-rfc8298bis-screamv2-01 section 4), with the draft's recommended values as defaults.
/// </summary>
public sealed class ScreamOptions
{
    /// <summary>Gets or sets the least target bitrate (TARGET_BITRATE_MIN), bits per second.</summary>
    public long MinBitrateBps { get; set; } = 150_000;

    /// <summary>Gets or sets the greatest target bitrate (TARGET_BITRATE_MAX), bits per second.</summary>
    public long MaxBitrateBps { get; set; } = 10_000_000;

    /// <summary>Gets or sets the target bitrate before the first feedback, bits per second.</summary>
    public long StartBitrateBps { get; set; } = 1_000_000;

    /// <summary>Gets or sets how the path's ECN marks are read.</summary>
    public EcnMode Ecn { get; set; } = EcnMode.L4s;

    /// <summary>Gets or sets the queue delay target's floor (QDELAY_TARGET_LO), milliseconds.</summary>
    public int QueueDelayTargetMs { get; set; } = 60;

    /// <summary>
    /// Gets or sets the queue delay target's ceiling (QDELAY_TARGET_HI), milliseconds, which the target may rise to
    /// when loss-based flows compete for the bottleneck.
    /// </summary>
    public int QueueDelayTargetMaxMs { get; set; } = 400;

    /// <summary>
    /// Gets or sets a value indicating whether the queue delay target follows competing loss-based traffic (section 4.5.4). Turning it off
    /// is only safe where no such traffic shares the bottleneck, such as a QoS bearer.
    /// </summary>
    public bool CompetingFlowCompensation { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the window grows more slowly the more the queue delay varies (REDUCE_JITTER,
    /// section 4.2.1.4). The rate is steadier and a deep queue fills less, but a path whose delay varies by 10 ms or more
    /// by itself, as most cellular ones do, is used at a fraction of its capacity.
    /// </summary>
    public bool ReduceJitter { get; set; }

    /// <summary>Gets or sets the reference window's floor (MIN_REF_WND), bytes.</summary>
    public int MinReferenceWindow { get; set; } = 3000;

    /// <summary>Gets or sets the largest data unit (MSS), bytes.</summary>
    public int MaxSegmentSize { get; set; } = 1200;

    /// <summary>Gets or sets the window scale on a loss event (BETA_LOSS).</summary>
    public double LossBeta { get; set; } = 0.7;

    /// <summary>Gets or sets the window scale on a classic ECN event (BETA_ECN).</summary>
    public double EcnBeta { get; set; } = 0.8;

    /// <summary>Gets or sets the average loss rate above which loss backs off (LOSS_RATE_THRESHOLD, section 4.5.2).</summary>
    public double LossRateThreshold { get; set; } = 0.01;

    /// <summary>Gets or sets the fraction of the window that it may grow by per round trip (MUL_INCREASE_FACTOR).</summary>
    public double MultiplicativeIncreaseFactor { get; set; } = 0.02;

    /// <summary>
    /// Gets or sets the virtual round trip (VIRTUAL_RTT), milliseconds: flows with shorter round trips share an L4S
    /// bottleneck as if they had this one.
    /// </summary>
    public int VirtualRttMs { get; set; } = 25;

    /// <summary>Gets or sets round trips after congestion over which growth stays cautious (POST_CONGESTION_DELAY_RTT).</summary>
    public int PostCongestionDelayRtts { get; set; } = 100;

    /// <summary>Gets or sets headroom of the pacing rate over the target (PACKET_PACING_HEADROOM).</summary>
    public double PacingHeadroom { get; set; } = 1.5;

    /// <summary>
    /// Gets or sets how much faster pacing may run as the target nears the maximum (MAX_RELAXED_PACING_FACTOR), so frames
    /// leave quickly on an uncongested path.
    /// </summary>
    public double MaxRelaxedPacingFactor { get; set; } = 4.0;
}
