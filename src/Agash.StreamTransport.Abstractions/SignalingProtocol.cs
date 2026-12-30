using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>
/// Wire-protocol constants shared by every signaling participant: the room-aware client, the signaling
/// router, and any external relay. Bumping <see cref="Version"/> means coordinating relay and client
/// deploys, so keep the message set additive.
/// </summary>
public static class SignalingProtocol
{
    /// <summary>The signaling protocol version. A peer whose version differs from the router's is rejected.</summary>
    public const int Version = 1;
}
