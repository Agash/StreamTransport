namespace Agash.StreamTransport.Adaptation;

/// <summary>The tunables of a <see cref="RecoveryPolicy"/>; the defaults follow libwebrtc's hybrid NACK/FEC.</summary>
public sealed record RecoveryPolicyOptions
{
    /// <summary>
    /// The chance of an unrecoverable group (two or more of its packets lost) FEC is sized for; what it
    /// leaves, retransmission repairs. 1%.
    /// </summary>
    public double TargetUnrecoverable { get; init; } = 0.01;

    /// <summary>Below this round trip, retransmission alone repairs in time and FEC is off. 20 ms.</summary>
    public TimeSpan RetransmitOnlyRoundTrip { get; init; } = TimeSpan.FromMilliseconds(20);

    /// <summary>
    /// Frames smaller than this carry too few packets for FEC to pay, below
    /// <see cref="SmallFrameRoundTrip"/>. 700 bytes.
    /// </summary>
    public int MinimumBytesPerFrame { get; init; } = 700;

    /// <summary>The round trip below which small frames get no FEC. 200 ms.</summary>
    public TimeSpan SmallFrameRoundTrip { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>The most frames one repair may span, so it arrives within a round trip of them. 6.</summary>
    public int MaximumFramesSpanned { get; init; } = 6;

    /// <summary>
    /// The largest group one repair protects: the longest FlexFEC mask's 110 bits. At low loss a large group
    /// keeps the repair rate down; the loss target and <see cref="MaximumFramesSpanned"/> bound it otherwise.
    /// </summary>
    public int MaximumGroupSize { get; init; } = 110;
}
