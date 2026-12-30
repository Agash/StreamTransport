using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>
/// The room state the router hands a peer on join: who else is present and which ICE servers to use
/// (STUN, plus any relay-provided TURN with ephemeral credentials).
/// </summary>
/// <param name="Code">The room code.</param>
/// <param name="Peers">The peers already in the room.</param>
/// <param name="IceServers">The ICE servers this peer should configure.</param>
public sealed record RoomState(
    RoomCode Code,
    ImmutableArray<PeerInfo> Peers,
    ImmutableArray<IceServer> IceServers
);
