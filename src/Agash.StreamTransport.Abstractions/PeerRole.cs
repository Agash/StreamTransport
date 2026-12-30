using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>The role a peer plays in a room.</summary>
public enum PeerRole
{
    /// <summary>Publishes a media stream into the room (the sending agent).</summary>
    [System.Text.Json.Serialization.JsonStringEnumMemberName("publisher")]
    Publisher,

    /// <summary>Consumes streams from the room (a receiving agent or browser).</summary>
    [System.Text.Json.Serialization.JsonStringEnumMemberName("subscriber")]
    Subscriber,
}
