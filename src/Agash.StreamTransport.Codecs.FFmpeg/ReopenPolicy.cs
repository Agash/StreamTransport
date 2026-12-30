namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// Decides when a rate change that costs a keyframe, as a reopen does, is worth one. The congestion controller moves the
/// target a few percent at a time, so an encoder that applies its rate only when opened reopens when the target has moved
/// well away from it.
/// </summary>
/// <param name="time">The clock.</param>
internal sealed class ReopenPolicy(TimeProvider time)
{
    private static readonly TimeSpan _outputWindow = TimeSpan.FromSeconds(1);

    // When the last change that cost a keyframe was made.
    private long? _keyframedAt;

    // Since when the target has stood above the rate the encoder holds by enough to reopen.
    private long? _risingSince;

    // What the encoder sends, in bits per second: an exponentially weighted sum of the bits it emitted, with a time
    // constant of the output window, which a steady rate settles to.
    private double _outputBits;
    private long? _outputAt;

    /// <summary>
    /// Whether to reopen. A fall is followed sooner than a rise: sending above a lowered target is what fills the
    /// bottleneck queue. Shortly after a change that cost a keyframe, the target is still pulled down by that keyframe
    /// (draft-ietf-ccwg-rfc8298bis-screamv2-01 section 4.4): it fills the sender queue, whose delay the rate adjustment
    /// integrates, and it is far above the nominal frame size, which frame_size_dev tracks. Following that fall would open
    /// the next keyframe, so only a collapse reopens until the keyframe's effect has passed. A rise is followed only once
    /// it has lasted as long: the target swings back up as each keyframe's effect fades, and a reopen for each swing is a
    /// keyframe for each. And a rate binds only when the encoder sends close to it: one sending far less (a still picture,
    /// a static screen) is held back by neither rate, and then the target follows the round trip alone (ref_wnd / s_rtt
    /// with the window application-limited), so a reopen would buy nothing but a keyframe.
    /// </summary>
    /// <param name="opened">The rate the encoder holds.</param>
    /// <param name="target">The rate wanted.</param>
    /// <param name="sinceKeyframedChange">The time since the last change that cost a keyframe.</param>
    /// <param name="risingFor">How long the target has stood well above the held rate.</param>
    /// <param name="output">What the encoder sends.</param>
    /// <param name="framesPerSecond">The frame rate.</param>
    /// <returns>Whether to reopen.</returns>
    public static bool WorthReopening(
        long opened,
        long target,
        TimeSpan sinceKeyframedChange,
        TimeSpan risingFor,
        double output,
        double framesPerSecond
    )
    {
        TimeSpan settle = KeyframeSettle(framesPerSecond);
        bool aboveTarget = output > target * 0.85;
        bool heldBack = output > opened * 0.7;
        return sinceKeyframedChange < settle
            ? target < opened * 0.5 && aboveTarget
            : (target < opened * 0.85 && aboveTarget)
                || (target > opened * 1.3 && risingFor >= settle && heldBack);
    }

    /// <summary>
    /// How long a keyframe disturbs the target. frame_size_dev decays by 1 - FRAME_SIZE_DEV_ALPHA (1/64) a frame: from its
    /// 0.2 cap, which a keyframe reaches, to a tenth of that takes ln(0.1) / ln(63/64), about 146 frames. The rate
    /// adjustment recovers sooner, within a few dozen frames.
    /// </summary>
    /// <param name="framesPerSecond">The frame rate.</param>
    /// <returns>The time.</returns>
    public static TimeSpan KeyframeSettle(double framesPerSecond) =>
        TimeSpan.FromSeconds(Math.Max(2, 150 / Math.Max(1, framesPerSecond)));

    /// <summary>Notes the rate wanted.</summary>
    /// <param name="held">The rate the encoder holds.</param>
    /// <param name="target">The rate wanted.</param>
    public void OnTarget(long held, long target)
    {
        if (target <= held * 1.3)
        {
            _risingSince = null;
        }
        else
        {
            _risingSince ??= time.GetTimestamp();
        }
    }

    /// <summary>Counts what the encoder made.</summary>
    /// <param name="bytes">The size of an access unit.</param>
    public void OnOutput(int bytes)
    {
        long now = time.GetTimestamp();
        _outputBits = Decayed(now) + (bytes * 8.0);
        _outputAt = now;
    }

    /// <summary>Notes a change that costs a keyframe.</summary>
    public void OnKeyframedChange()
    {
        _keyframedAt = time.GetTimestamp();
        _risingSince = null;
    }

    /// <summary>Whether the last keyframe's effect has passed.</summary>
    /// <param name="framesPerSecond">The frame rate.</param>
    /// <returns>Whether it has.</returns>
    public bool HasSettled(double framesPerSecond) =>
        SinceKeyframedChange() >= KeyframeSettle(framesPerSecond);

    /// <summary>Whether the target is worth a keyframe now.</summary>
    /// <param name="held">The rate the encoder holds.</param>
    /// <param name="target">The rate wanted.</param>
    /// <param name="framesPerSecond">The frame rate.</param>
    /// <returns>Whether it is.</returns>
    public bool IsWorthReopening(long held, long target, double framesPerSecond) =>
        WorthReopening(
            held,
            target,
            SinceKeyframedChange(),
            _risingSince is { } since ? time.GetElapsedTime(since) : TimeSpan.Zero,
            Decayed(time.GetTimestamp()) / _outputWindow.TotalSeconds,
            framesPerSecond
        );

    private TimeSpan SinceKeyframedChange() =>
        _keyframedAt is { } at ? time.GetElapsedTime(at) : TimeSpan.MaxValue;

    private double Decayed(long now) =>
        _outputAt is { } at
            ? _outputBits
                * Math.Exp(-time.GetElapsedTime(at, now).TotalSeconds / _outputWindow.TotalSeconds)
            : 0;
}
