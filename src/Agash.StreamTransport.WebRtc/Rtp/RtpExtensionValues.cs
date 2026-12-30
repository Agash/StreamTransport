using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>The header extension values one RTP packet carries; null where it carries none.</summary>
/// <param name="AbsoluteCaptureTimeNtp">The capture time as a UQ32.32 NTP timestamp.</param>
/// <param name="VideoTiming">The frame's sender timing.</param>
/// <param name="PlayoutDelay">The playout delay the sender asks for.</param>
/// <param name="TransportSequence">
/// The transport-wide sequence number, read from a received packet; a sent one gets it as it leaves (see
/// <see cref="RtpExtensionMap.InsertTransportSequence"/>).
/// </param>
/// <param name="Mid">The media section the stream belongs to (RFC 9143 section 15.2).</param>
/// <param name="AudioLevel">The audio level byte (RFC 6464 section 3): the V bit, then -dBov in 7 bits.</param>
/// <param name="VideoOrientation">
/// The CVO byte (3GPP TS 26.114 section 7.4.5): camera, flip, then the rotation in R1 R0.
/// </param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct RtpExtensionValues(
    ulong? AbsoluteCaptureTimeNtp = null,
    VideoTiming? VideoTiming = null,
    PlayoutDelay? PlayoutDelay = null,
    ushort? TransportSequence = null,
    RtpMid? Mid = null,
    byte? AudioLevel = null,
    byte? VideoOrientation = null
)
{
    /// <summary>Gets a value indicating whether the packet carries none.</summary>
    public bool IsEmpty =>
        AbsoluteCaptureTimeNtp is null
        && VideoTiming is null
        && PlayoutDelay is null
        && TransportSequence is null
        && Mid is null
        && AudioLevel is null
        && VideoOrientation is null;
}
