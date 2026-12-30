using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>What both sides agreed for audio.</summary>
/// <param name="Format">The codec and its parameters.</param>
/// <param name="SendLimitBitsPerSecond">
/// The most audio the peer takes from this side, in bits per second; null for no limit.
/// </param>
/// <param name="RemoteTrack">The track the peer sends, as it names it; null when it names none.</param>
public sealed record NegotiatedAudio(
    AudioCodecFormat Format,
    long? SendLimitBitsPerSecond = null,
    MediaTrackIdentity? RemoteTrack = null
);
