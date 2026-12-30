using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>What both sides agreed.</summary>
/// <param name="Video">The video, or null when none was agreed.</param>
/// <param name="Audio">The audio, or null when none was agreed.</param>
/// <param name="Synchronized">
/// Whether the peer's audio and video play out in sync: they share an RTCP CNAME (RFC 3550 section 6.5.1)
/// and, where the peer names MediaStreams, the same one (RFC 8830 section 1). Tracks that are not are
/// buffered each on its own.
/// </param>
public sealed record NegotiatedMedia(
    NegotiatedVideo? Video,
    NegotiatedAudio? Audio,
    bool Synchronized = true
);
