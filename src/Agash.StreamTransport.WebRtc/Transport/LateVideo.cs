namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>
/// Decides when video waiting to be sent has become too old to send. A path that stops or collapses leaves
/// seconds of frames behind the congestion window, and sending them all would keep the stream that late. The
/// SCReAMv2 draft (section 3) lets a sender discard late frames and send a new keyframe where low delay
/// matters, as its reference implementation does; what waits goes once the keyframe is there to replace it.
/// Called for one frame at a time.
/// </summary>
internal sealed class LateVideo
{
    /// <summary>How long video may wait before it is replaced.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(500);

    private bool _waiting;
    private TimeSpan _askedAt;
    private long _keyframeSentAt;
    private long _sent;
    private TimeSpan _progressAt;

    /// <summary>What to do with the next encoded frame.</summary>
    /// <param name="keyframe">Whether it is a keyframe.</param>
    /// <param name="bytes">Its size.</param>
    /// <param name="queueDelay">How long the oldest waiting video packet has waited.</param>
    /// <param name="sentBytes">The video bytes sent so far.</param>
    /// <param name="now">The time.</param>
    /// <returns>The step.</returns>
    public LateVideoStep Next(
        bool keyframe,
        int bytes,
        TimeSpan queueDelay,
        long sentBytes,
        TimeSpan now
    )
    {
        if (sentBytes != _sent)
        {
            _sent = sentBytes;
            _progressAt = now;
        }

        // A keyframe that is on its way is left alone however long it takes, or a slow path would replace
        // each one before it is through. Once nothing moves it is as old as the rest.
        bool keyframeLeaving = sentBytes < _keyframeSentAt && now - _progressAt < Limit;
        bool late = queueDelay > Limit && !keyframeLeaving;
        if (!_waiting && !late)
        {
            return LateVideoStep.Send;
        }

        if (keyframe)
        {
            _waiting = false;
            _keyframeSentAt = sentBytes + bytes;
            _progressAt = now;
            return LateVideoStep.Replace;
        }

        if (_waiting && now - _askedAt < Limit)
        {
            return LateVideoStep.Skip;
        }

        _waiting = true;
        _askedAt = now;
        return LateVideoStep.SkipAndRequestKeyframe;
    }
}
