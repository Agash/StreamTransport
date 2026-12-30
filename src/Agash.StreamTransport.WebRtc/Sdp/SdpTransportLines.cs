using System.Collections.Immutable;
using Agash.StreamTransport.WebRtc.Ice;
using Dtls.Core;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>
/// A section's transport. RFC 9143 section 7.1.3: what the tagged section of a BUNDLE group says about the transport
/// holds for every section bundled with it; what neither says may stand at session level.
/// </summary>
/// <param name="section">The section.</param>
/// <param name="tagged">The tagged section, when this one is bundled with another.</param>
/// <param name="session">The session's lines.</param>
internal sealed class SdpTransportLines(
    SdpMediaSection section,
    SdpMediaSection? tagged,
    SdpSessionSection session
)
{
    // From the section outwards: the first that states something says it.
    private readonly SdpSection[] _outwards = tagged is null
        ? [section, session]
        : [section, tagged, session];

    /// <summary>Gets the ICE username fragment; empty when none is stated.</summary>
    public string IceUfrag => First(static s => s.IceUfrag) ?? "";

    /// <summary>Gets the ICE password; empty when none is stated.</summary>
    public string IcePwd => First(static s => s.IcePwd) ?? "";

    /// <summary>Gets the ICE options.</summary>
    public IceOptions IceOptions =>
        section.IceOptions ?? tagged?.IceOptions ?? session.IceOptions ?? IceOptions.None;

    /// <summary>Gets the certificate fingerprints.</summary>
    public ImmutableArray<DtlsFingerprint> Fingerprints =>
        First(static s => s.Fingerprints.Count > 0 ? s.Fingerprints : null)?.ToImmutable() ?? [];

    /// <summary>Gets the DTLS role, actpass when none is stated; null when it is one DTLS does not use.</summary>
    public SdpSetup? Setup =>
        First(static s => s.SetupSeen ? s : null) is { } stated ? stated.Setup : SdpSetup.ActPass;

    /// <summary>Gets the DTLS association's id (RFC 8842 section 4), which has no session-level form.</summary>
    public string? TlsId => section.TlsId ?? tagged?.TlsId;

    /// <summary>Gets a value indicating whether RTP and RTCP share the transport.</summary>
    public bool RtcpMux => section.RtcpMux || tagged is { RtcpMux: true };

    /// <summary>Gets a value indicating whether they share it without a fallback.</summary>
    public bool RtcpMuxOnly => section.RtcpMuxOnly || tagged is { RtcpMuxOnly: true };

    /// <summary>Gets a value indicating whether reduced-size RTCP is taken.</summary>
    public bool RtcpReducedSize => section.RtcpReducedSize || tagged is { RtcpReducedSize: true };

    private T? First<T>(Func<SdpSection, T?> read)
        where T : class
    {
        foreach (SdpSection lines in _outwards)
        {
            if (read(lines) is { } stated)
            {
                return stated;
            }
        }

        return null;
    }
}
