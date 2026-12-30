using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>The router's acknowledgement of <see cref="HelloMessage"/>: the assigned id and room state.</summary>
/// <param name="PeerId">The id the router minted for this peer.</param>
/// <param name="RoomState">A snapshot of the room and the ICE servers to use.</param>
public sealed record WelcomeMessage(PeerId PeerId, RoomState RoomState) : SignalingMessage;
