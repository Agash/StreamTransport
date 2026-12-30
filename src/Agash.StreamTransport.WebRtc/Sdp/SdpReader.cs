using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>
/// Parses WebRTC SDP into a <see cref="SdpDescription"/>. Tolerant and line-oriented: what the session
/// states (ICE credentials, fingerprint, setup, direction) holds for the media descriptions that omit it, as a
/// browser may place it at either level.
/// </summary>
public static class SdpReader
{
    /// <summary>Parses SDP text. Returns <see langword="false"/> if no usable media section is found.</summary>
    /// <param name="sdp">The text.</param>
    /// <param name="description">The description.</param>
    /// <returns>Whether it could be read.</returns>
    public static bool TryParse(string sdp, [NotNullWhen(true)] out SdpDescription? description)
    {
        description = null;
        if (string.IsNullOrWhiteSpace(sdp))
        {
            return false;
        }

        SdpSessionSection session = new();
        List<SdpMediaSection> media = [];
        bool iceLite = false;

        // Where a line belongs. A media description this reader cannot read is null: its lines must not reach
        // the session.
        SdpSection? current = session;
        foreach (string raw in sdp.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length < 2 || line[1] != '=')
            {
                continue;
            }

            string value = line[2..].Trim();
            if (line[0] == 'm')
            {
                var section = SdpMediaSection.Start(value);
                if (section is not null)
                {
                    media.Add(section);
                }

                current = section;
                continue;
            }

            switch (line[0])
            {
                case 'o' when current == session:
                    session.ReadOrigin(value);
                    break;
                case 'b' when current?.TryApplyBandwidth(value) == false:
                    return false;
                case 'a':
                    int colon = value.IndexOf(':', StringComparison.Ordinal);
                    string name = colon < 0 ? value : value[..colon];
                    iceLite |= current is not null && name == "ice-lite";
                    current?.Apply(name, colon < 0 ? "" : value[(colon + 1)..].Trim());
                    break;
            }
        }

        if (media.Count == 0 || Describe(session, media) is not { } sections)
        {
            return false;
        }

        description = new SdpDescription
        {
            Media = sections,
            IceLite = iceLite,
            BundleGroup = session.BundleGroup,
            SessionId = session.Id,
            SessionVersion = session.Version,
            Bandwidth = session.Bandwidth,
        };
        return true;
    }

    // RFC 9143 section 7.1.3: in an answer or a subsequent offer the BUNDLE attributes (IDENTICAL and
    // TRANSPORT: ICE, DTLS, rtcp-mux) appear only in the tagged section and apply to every section bundled with
    // it, so a bundled section without its own takes the tagged section's. Null when a section cannot be
    // negotiated.
    private static ImmutableArray<SdpMediaDescription>? Describe(
        SdpSessionSection session,
        List<SdpMediaSection> media
    )
    {
        ImmutableArray<string> group = session.BundleGroup ?? [];
        SdpMediaSection? tagged = TaggedSection(media, group);
        ImmutableArray<SdpMediaDescription>.Builder sections =
            ImmutableArray.CreateBuilder<SdpMediaDescription>(media.Count);
        foreach (SdpMediaSection section in media)
        {
            bool bundled =
                section != tagged && group.Contains(section.Mid ?? "", StringComparer.Ordinal);
            if (section.Build(session, bundled ? tagged : null, sections.Count) is not { } read)
            {
                return null;
            }

            sections.Add(read);
        }

        return sections.DrainToImmutable();
    }

    // The section a BUNDLE group's attributes come from: the first of its list with a port, so neither
    // rejected nor bundle-only (RFC 9143 sections 7.2.1 and 7.3.1).
    private static SdpMediaSection? TaggedSection(
        List<SdpMediaSection> media,
        ImmutableArray<string> group
    )
    {
        foreach (string mid in group)
        {
            if (media.Find(m => m.Mid == mid && !m.PortZero) is { } tagged)
            {
                return tagged;
            }
        }

        return null;
    }
}
