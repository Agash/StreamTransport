using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>The two ends of the path a session's media takes.</summary>
/// <param name="Local">This side's endpoint.</param>
/// <param name="Remote">The peer's endpoint.</param>
/// <param name="Relayed">Whether media goes through a relay rather than directly between the peers.</param>
public readonly record struct MediaRoute(EndPoint Local, EndPoint Remote, bool Relayed = false);
