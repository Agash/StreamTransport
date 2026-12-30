using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>
/// The sender's encode timing of one video frame, as offsets from its capture, for tracing latency frame by
/// frame (a timing frame). The transport adds when packetization finished and the last packet left.
/// </summary>
/// <param name="EncodeStart">When the encoder took the frame.</param>
/// <param name="EncodeFinish">When the encoder produced it.</param>
/// <param name="Reasons">Why the frame is timed.</param>
public readonly record struct FrameSendTiming(
    TimeSpan EncodeStart,
    TimeSpan EncodeFinish,
    FrameTimingReasons Reasons
);
