using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport;

/// <summary>A session the publisher serves, with the peer it serves.</summary>
/// <param name="Peer">The subscriber.</param>
/// <param name="Session">The session.</param>
public readonly record struct PublishedSession(PeerId Peer, IMediaSession Session);
