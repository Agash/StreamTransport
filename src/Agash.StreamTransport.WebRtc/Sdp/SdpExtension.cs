using System.Diagnostics.CodeAnalysis;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>
/// One RTP header extension mapping (<c>a=extmap</c>, RFC 8285 section 5): the local identifier the
/// extension travels under, the URI naming it, and an optional direction.
/// </summary>
/// <param name="Id">The identifier: 1 to 14 for the one-byte form, up to 255 for the two-byte form.</param>
/// <param name="Uri">The URI naming the extension.</param>
/// <param name="Direction">The direction, when the mapping states one; otherwise the section's.</param>
/// <param name="Attributes">
/// The extension's own attributes after the URI, as written (<c>vad=off</c> for the audio level); null
/// for none.
/// </param>
[SuppressMessage(
    "Design",
    "CA1054",
    Justification = "An identifier compared as text, never followed."
)]
[SuppressMessage(
    "Design",
    "CA1056",
    Justification = "An identifier compared as text, never followed."
)]
public readonly record struct SdpExtension(
    int Id,
    string Uri,
    SdpDirection? Direction = null,
    string? Attributes = null
);
