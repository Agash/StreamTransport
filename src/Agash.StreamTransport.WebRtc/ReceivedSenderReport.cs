using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc;

/// <summary>An RTCP sender report from the peer (RFC 3550 section 6.4.1): the wall clock of an RTP timestamp.</summary>
/// <param name="Ssrc">The stream it is about.</param>
/// <param name="NtpTimestamp">The sender's wall clock, as a 64-bit NTP timestamp.</param>
/// <param name="RtpTimestamp">The stream's RTP timestamp at that time.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct ReceivedSenderReport(
    uint Ssrc,
    ulong NtpTimestamp,
    uint RtpTimestamp
);
