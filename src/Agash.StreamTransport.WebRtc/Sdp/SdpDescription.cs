using System.Collections.Immutable;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>A WebRTC session description: the BUNDLE group plus its media sections (JSEP, RFC 8829).</summary>
public sealed record SdpDescription
{
    /// <summary>Gets or initializes the media sections, in m-line order.</summary>
    public required ImmutableArray<SdpMediaDescription> Media { get; init; }

    /// <summary>Gets or initializes the session identifier for the <c>o=</c> line.</summary>
    public long SessionId { get; init; } = SecureRandom.SessionId();

    /// <summary>
    /// Gets or initializes the <c>o=</c> session version: the same session id across a connection's descriptions, the version
    /// one higher each time the description changes (RFC 3264 section 8, RFC 8866 section 5.2).
    /// </summary>
    public long SessionVersion { get; init; } = 1;

    /// <summary>
    /// Gets or initializes the mids of the BUNDLE group (<c>a=group:BUNDLE</c>, RFC 9143), offerer-tagged first; null when the
    /// description has none. An answer has one only when the offer did (section 7.3).
    /// </summary>
    public ImmutableArray<string>? BundleGroup { get; init; }

    /// <summary>
    /// Gets the section whose transport the session runs on: with a BUNDLE group, the tagged section, the
    /// first in the group's list that is neither rejected nor bundle-only (RFC 9143 sections 7.2.1 and
    /// 7.3.1), which may be any of the <c>m=</c> lines; without one, the first section not rejected. Its
    /// ICE, DTLS and RTCP attributes apply to every section bundled with it (section 7.1.3).
    /// </summary>
    public SdpMediaDescription TransportSection
    {
        get
        {
            if (BundleGroup is { } group)
            {
                foreach (string mid in group)
                {
                    foreach (SdpMediaDescription section in Media)
                    {
                        if (section.Mid == mid && !section.Rejected && !section.BundleOnly)
                        {
                            return section;
                        }
                    }
                }
            }

            foreach (SdpMediaDescription section in Media)
            {
                if (!section.Rejected)
                {
                    return section;
                }
            }

            return Media[0];
        }
    }

    /// <summary>Gets or initializes a value indicating whether the peer runs ICE-lite (<c>a=ice-lite</c>), answering checks without making its own.</summary>
    public bool IceLite { get; init; }

    /// <summary>
    /// Gets or initializes the session-level bandwidth lines: <c>CT</c> for all sections together, and <c>RS</c> and <c>RR</c>
    /// for the RTP session's RTCP. A session-level <c>AS</c> is not read (RFC 8829 section 5.10).
    /// </summary>
    public SdpBandwidth Bandwidth { get; init; }
}
