using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>
/// The timing a received video frame carried and how it arrived: the sender's stamps as offsets from
/// capture on its clock, and when the frame's first and last packets reached this side, on this side's
/// wall clock.
/// </summary>
/// <param name="Reasons">Why the sender timed the frame.</param>
/// <param name="EncodeStart">When the sender's encoder took the frame.</param>
/// <param name="EncodeFinish">When the sender's encoder produced it.</param>
/// <param name="PacketizationFinish">When the sender had its packets queued.</param>
/// <param name="PacerExit">When its last packet left the sender.</param>
/// <param name="FirstPacketReceived">When its first packet arrived here.</param>
/// <param name="LastPacketReceived">When its last packet arrived here.</param>
public readonly record struct VideoReceiveTiming(
    FrameTimingReasons Reasons,
    TimeSpan EncodeStart,
    TimeSpan EncodeFinish,
    TimeSpan PacketizationFinish,
    TimeSpan PacerExit,
    NtpTime FirstPacketReceived,
    NtpTime LastPacketReceived
);
