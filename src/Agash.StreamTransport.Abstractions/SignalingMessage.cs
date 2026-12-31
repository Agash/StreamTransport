using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>
/// Base type for every message on the signaling wire. The same set flows in both directions; some
/// variants are only ever sent one way in practice (the router sends <see cref="WelcomeMessage"/>,
/// clients send <see cref="HelloMessage"/>). Polymorphic JSON uses a <c>type</c> discriminator so the
/// shape is identical across the WebSocket relay and a SignalR hub.
/// </summary>
/// <remarks>
/// The types are listed for their names on the wire: inferred from the closed hierarchy, a discriminator would be the
/// type's name in .NET.
/// </remarks>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(HelloMessage), "hello")]
[JsonDerivedType(typeof(WelcomeMessage), "welcome")]
[JsonDerivedType(typeof(SdpMessage), "sdp")]
[JsonDerivedType(typeof(IceMessage), "ice_candidate")]
[JsonDerivedType(typeof(PeerJoinedMessage), "peer_joined")]
[JsonDerivedType(typeof(PeerLeftMessage), "peer_left")]
[JsonDerivedType(typeof(PeerControlMessage), "peer_control")]
[JsonDerivedType(typeof(SignalingErrorMessage), "error")]
public closed record SignalingMessage;
