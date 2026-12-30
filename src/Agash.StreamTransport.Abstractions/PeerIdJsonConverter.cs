using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>Serializes <see cref="PeerId"/> as a bare JSON number.</summary>
internal sealed class PeerIdJsonConverter : JsonConverter<PeerId>
{
    public override PeerId Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options
    ) => new(reader.GetInt64());

    public override void Write(
        Utf8JsonWriter writer,
        PeerId value,
        JsonSerializerOptions options
    ) => writer.WriteNumberValue(value.Value);
}
