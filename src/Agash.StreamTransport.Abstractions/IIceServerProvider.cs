using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>
/// Supplies the ICE servers a joining peer should use. The STUN-only implementation advertises the
/// host's STUN endpoint; a future TURN implementation mints ephemeral credentials per peer.
/// </summary>
public interface IIceServerProvider
{
    /// <summary>Build the ICE-server list for a peer that is joining a room.</summary>
    ImmutableArray<IceServer> GetIceServersForPeer();
}
