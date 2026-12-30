using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Streams;

/// <summary>
/// Thins a source to at most so many frames a second. Frames are held to a schedule and not to the frame
/// before them, so a source at the cap whose frames come unevenly loses none; one that runs faster loses
/// what is over. libwebrtc's frame rate controller works the same way.
/// </summary>
/// <param name="framesPerSecond">The most frames a second.</param>
internal sealed class FrameRateCap(double framesPerSecond)
{
    private readonly TimeSpan _interval = TimeSpan.FromSeconds(1 / framesPerSecond);
    private MediaTime? _due;

    /// <summary>Whether a frame is within the cap; one that is takes its place in the schedule.</summary>
    /// <param name="time">The frame's capture time.</param>
    /// <returns>Whether to send it.</returns>
    public bool Accepts(MediaTime time)
    {
        // The schedule starts half a frame early, which is how much sooner than its turn a frame may come.
        // It starts over when the source paused or its clock stepped.
        if (_due is not { } due || (time - due).Duration() >= 2 * _interval)
        {
            _due = time + (_interval / 2);
            return true;
        }

        if (time < due)
        {
            return false;
        }

        _due = due + _interval;
        return true;
    }
}
