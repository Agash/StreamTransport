using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>What a session offers to send and receive.</summary>
/// <param name="Video">The video, or null for none.</param>
/// <param name="Audio">The audio, or null for none.</param>
public sealed record MediaOffer(VideoOffer? Video, AudioOffer? Audio);
