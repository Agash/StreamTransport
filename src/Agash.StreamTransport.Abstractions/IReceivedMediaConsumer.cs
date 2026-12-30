using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>
/// Takes the media a transport receives, on the transport's receive thread. Each frame's buffer passes to
/// the consumer, which disposes it.
/// </summary>
public interface IReceivedMediaConsumer
{
    /// <summary>A complete video access unit.</summary>
    /// <param name="frame">The access unit.</param>
    /// <param name="keyframe">Whether it can be decoded on its own.</param>
    /// <param name="capture">When the sender captured it, on the sender's wall clock, when known.</param>
    /// <param name="timing">The frame's timing, when the sender timed it.</param>
    /// <param name="orientation">How to turn the decoded picture upright, as the sender signals it.</param>
    void OnVideoFrame(
        EncodedFrameBuffer frame,
        bool keyframe,
        NtpTime? capture,
        VideoReceiveTiming? timing,
        VideoOrientation orientation
    );

    /// <summary>An audio packet.</summary>
    /// <param name="packet">The packet.</param>
    /// <param name="sequence">Its number in the stream, so a gap shows how many were lost.</param>
    /// <param name="position">Where it starts on the stream's timeline.</param>
    /// <param name="capture">When the sender captured its first sample, when known.</param>
    /// <param name="level">Its audio level (RFC 6464), when the sender measured it.</param>
    void OnAudioPacket(
        EncodedFrameBuffer packet,
        long sequence,
        TimeSpan position,
        NtpTime? capture,
        AudioLevel? level
    );

    /// <summary>The sender asked for its video to play within a delay range, or changed the range it asked for.</summary>
    /// <param name="range">The range.</param>
    void OnPlayoutDelayRequested(PlayoutDelayRange range) { }
}
