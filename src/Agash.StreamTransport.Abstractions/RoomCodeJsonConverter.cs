using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>Serializes <see cref="RoomCode"/> as a bare JSON string.</summary>
internal sealed class RoomCodeJsonConverter : JsonConverter<RoomCode>
{
    public override RoomCode Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options
    ) => new(reader.GetString() ?? string.Empty);

    public override void Write(
        Utf8JsonWriter writer,
        RoomCode value,
        JsonSerializerOptions options
    ) => writer.WriteStringValue(value.Value);
}
