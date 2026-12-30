using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>A snapshot of one peer in a room.</summary>
/// <param name="PeerId">The peer's id.</param>
/// <param name="Role">The peer's role.</param>
public readonly record struct PeerInfo(PeerId PeerId, PeerRole Role);
