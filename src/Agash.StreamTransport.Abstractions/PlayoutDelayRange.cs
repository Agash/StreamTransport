using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>
/// The range a sender asks a receiver to keep its video playout delay in: the playout-delay header
/// extension libwebrtc and browsers read. Zero for both renders each frame as soon as it is decoded.
/// </summary>
/// <param name="Minimum">The least delay.</param>
/// <param name="Maximum">The most delay.</param>
public readonly record struct PlayoutDelayRange(TimeSpan Minimum, TimeSpan Maximum);
