using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>
/// The bandwidth lines of a description or a section (<c>b=</c>, RFC 8866 section 5.8), all in bits per
/// second: <c>AS</c> and <c>CT</c> are written in kilobits per second, <c>TIAS</c> (RFC 3890) and <c>RS</c>
/// and <c>RR</c> (RFC 3556) in bits per second. A section carries <c>AS</c>, <c>TIAS</c>, <c>RS</c> and
/// <c>RR</c>; a description <c>CT</c>, <c>RS</c> and <c>RR</c>, as JSEP (RFC 8829 section 5.10) applies them.
/// Null where the line is absent.
/// </summary>
/// <param name="ApplicationSpecific">
/// <c>b=AS</c>: the most the section's media may take, transport overhead included.
/// </param>
/// <param name="TransportIndependent">
/// <c>b=TIAS</c>: the most the section's media may take without transport overhead.
/// </param>
/// <param name="RtcpSenders">
/// <c>b=RS</c>: the RTCP bandwidth for active senders (RFC 3556 section 2).
/// </param>
/// <param name="RtcpReceivers">
/// <c>b=RR</c>: the RTCP bandwidth for the other participants (RFC 3556 section 2).
/// </param>
/// <param name="ConferenceTotal">
/// <c>b=CT</c>, session level: the most all sections together may take.
/// </param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct SdpBandwidth(
    long? ApplicationSpecific = null,
    long? TransportIndependent = null,
    long? RtcpSenders = null,
    long? RtcpReceivers = null,
    long? ConferenceTotal = null
)
{
    /// <summary>Gets a value indicating whether no bandwidth line is present.</summary>
    public bool IsEmpty =>
        ApplicationSpecific is null
        && TransportIndependent is null
        && RtcpSenders is null
        && RtcpReceivers is null
        && ConferenceTotal is null;

    /// <summary>
    /// Gets the most RTP the section's sender may send, in bits per second (RFC 8829 section 5.10): the
    /// <c>TIAS</c> value, or one derived from <c>AS</c> as 95% of it (5% is RTCP's) less 50 packets a second
    /// of 40-byte headers. Null when the section sets neither.
    /// </summary>
    public long? MaximumRtpBitsPerSecond =>
        TransportIndependent
        ?? (
            ApplicationSpecific is { } bits ? Math.Max(0, (bits / 100 * 95) - (50 * 40 * 8)) : null
        );
}
