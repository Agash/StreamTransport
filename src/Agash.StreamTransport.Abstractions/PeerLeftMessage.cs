using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>The router notifies the other peers when someone leaves.</summary>
/// <param name="PeerId">The peer that left.</param>
public sealed record PeerLeftMessage(PeerId PeerId) : SignalingMessage;
