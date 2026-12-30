using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>First message a peer sends; the router validates the version and either joins or rejects.</summary>
/// <param name="ProtocolVersion">The client's <see cref="SignalingProtocol.Version"/>.</param>
/// <param name="Role">The role the peer wants to play.</param>
/// <param name="Room">The room code to join.</param>
public sealed record HelloMessage(int ProtocolVersion, PeerRole Role, RoomCode Room)
    : SignalingMessage;
