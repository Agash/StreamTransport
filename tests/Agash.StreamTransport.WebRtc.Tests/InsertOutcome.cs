using Agash.StreamTransport.WebRtc.Rtp;

namespace Agash.StreamTransport.WebRtc.Tests;

/// <summary>What one inserted packet produced: the frames it completed and whether a keyframe is needed.</summary>
internal readonly record struct InsertOutcome(
    List<RtpFrameBuffer.AssembledFrame> Frames,
    bool KeyframeRequired
);
