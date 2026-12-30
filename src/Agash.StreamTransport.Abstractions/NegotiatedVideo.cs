using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>What both sides agreed for video.</summary>
/// <param name="Encode">The format to encode, holding what the receiver declared it decodes.</param>
/// <param name="Decode">The format to decode.</param>
/// <param name="Alpha">How alpha travels.</param>
/// <param name="SendLimitBitsPerSecond">
/// The most video the peer takes from this side, in bits per second; null for no limit.
/// </param>
/// <param name="RemoteTrack">The track the peer sends, as it names it; null when it names none.</param>
public sealed record NegotiatedVideo(
    VideoCodecFormat Encode,
    VideoCodecFormat Decode,
    AlphaLayout Alpha,
    long? SendLimitBitsPerSecond = null,
    MediaTrackIdentity? RemoteTrack = null
);
