using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>The router notifies the other peers when someone joins.</summary>
/// <param name="Peer">The peer that joined.</param>
public sealed record PeerJoinedMessage(PeerInfo Peer) : SignalingMessage;
