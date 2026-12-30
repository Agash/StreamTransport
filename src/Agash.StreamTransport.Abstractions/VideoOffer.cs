using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>What a session offers for video.</summary>
/// <param name="Codecs">The codecs, most preferred first.</param>
/// <param name="Sends">Whether this side sends video.</param>
/// <param name="Receives">Whether this side receives video.</param>
/// <param name="MaximumReceiveBitsPerSecond">
/// The most video the peer may send this side, in bits per second; null for no limit.
/// </param>
public sealed record VideoOffer(
    ImmutableArray<VideoCodecOffer> Codecs,
    bool Sends,
    bool Receives,
    long? MaximumReceiveBitsPerSecond = null
);
