using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>A connection-level signaling error reported by the router; usually fatal for that peer.</summary>
public enum SignalingErrorCode
{
    /// <summary>The peer's protocol version does not match the router's.</summary>
    [System.Text.Json.Serialization.JsonStringEnumMemberName("versionMismatch")]
    VersionMismatch,

    /// <summary>The room has reached its peer limit.</summary>
    [System.Text.Json.Serialization.JsonStringEnumMemberName("roomFull")]
    RoomFull,

    /// <summary>No room exists with the requested code.</summary>
    [System.Text.Json.Serialization.JsonStringEnumMemberName("roomNotFound")]
    RoomNotFound,

    /// <summary>A message could not be parsed or was not valid for the current state.</summary>
    [System.Text.Json.Serialization.JsonStringEnumMemberName("invalidMessage")]
    InvalidMessage,

    /// <summary>An unexpected server-side failure.</summary>
    [System.Text.Json.Serialization.JsonStringEnumMemberName("internal")]
    Internal,
}
