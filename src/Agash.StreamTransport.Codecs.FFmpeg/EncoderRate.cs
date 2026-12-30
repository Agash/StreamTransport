namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// Decides when a running encoder is given a new rate, and which, so that what it sends follows the target.
/// </summary>
/// <remarks>
/// Congestion control moves the target every few feedback reports. Encoders whose rate control starts over with
/// each change (AMF and Direct3D 12 do) never get to hold a rate that moves with every frame, and send several
/// times as much. A small change therefore waits for the next review, as libwebrtc's BitrateAdjuster has it: a
/// second and 30 frames after the last one. A clear fall is given at once, since sending above a lowered target
/// fills the queue of the bottleneck; a clear rise waits 30 frames, so that a target swinging up and down does
/// not restart the encoder on every swing, unless it doubles the rate: an encoder held far too low skips frames. An encoder that sends more than it was asked for is asked for less by
/// that factor, down to half; one that sends less is never asked for more than the target.
/// </remarks>
/// <param name="bitsPerSecond">The rate the encoder was opened at.</param>
internal sealed class EncoderRate(long bitsPerSecond)
{
    private const int ReviewFrames = 30;
    private const double ClearChange = 0.1;
    private const double SmallestChange = 0.03;
    private const double Tolerance = 0.05;
    private const double LeastCorrection = 0.5;
    private static readonly TimeSpan _reviewInterval = TimeSpan.FromSeconds(1);

    private long _given = bitsPerSecond;
    private double _correction = 1;
    private int _framesSinceGiven;
    private int _framesSinceReview;
    private TimeSpan? _reviewedAt;
    private TimeSpan _lastFrame;
    private long _lastTarget = bitsPerSecond;

    // Since the last review: the bits sent, and the bits the target allowed.
    private long _sent;
    private double _allowed;

    /// <summary>Counts what the encoder made.</summary>
    /// <param name="bytes">The size of an access unit.</param>
    public void OnOutput(int bytes) => _sent += bytes * 8L;

    /// <summary>Called before each frame: the rate to give the encoder with it.</summary>
    /// <param name="now">The frame's time.</param>
    /// <param name="target">The rate the stream may have, in bits per second.</param>
    /// <returns>The new rate in bits per second, or null to leave the encoder as it is.</returns>
    public long? Next(TimeSpan now, long target)
    {
        if (_reviewedAt is not { } reviewedAt)
        {
            _reviewedAt = reviewedAt = now;
        }
        else
        {
            _allowed += _lastTarget * (now - _lastFrame).TotalSeconds;
            _framesSinceGiven++;
            _framesSinceReview++;
        }

        _lastFrame = now;
        _lastTarget = target;
        bool review = now - reviewedAt >= _reviewInterval && _framesSinceReview >= ReviewFrames;
        if (review)
        {
            Correct();
            _reviewedAt = now;
            _framesSinceReview = 0;
            _sent = 0;
            _allowed = 0;
        }

        long wanted = Math.Max(1, (long)(target * _correction));
        double change = (wanted - _given) / (double)_given;
        bool due =
            change < -ClearChange
            || change >= 1
            || (change > ClearChange && _framesSinceGiven >= ReviewFrames)
            || (review && Math.Abs(change) > SmallestChange);
        if (!due)
        {
            return null;
        }

        _given = wanted;
        _framesSinceGiven = 0;
        return wanted;
    }

    private void Correct()
    {
        double used = _allowed > 0 ? _sent / _allowed : 1;
        if (used > 1 + Tolerance || (used < 1 - Tolerance && _correction < 1))
        {
            _correction = used > 0 ? Math.Clamp(_correction / used, LeastCorrection, 1) : 1;
        }
    }
}
