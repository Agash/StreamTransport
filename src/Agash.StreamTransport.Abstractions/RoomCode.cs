using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>
/// A short, human-friendly room identifier (the router mints these and clients pass them around).
/// Serializes as a bare JSON string so browser clients can read it directly.
/// </summary>
[JsonConverter(typeof(RoomCodeJsonConverter))]
public readonly record struct RoomCode(string Value)
{
    /// <inheritdoc/>
    public override string ToString() => Value;
}
