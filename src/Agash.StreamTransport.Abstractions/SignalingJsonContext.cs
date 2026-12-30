using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>Source-generated (reflection-free, AOT-safe) serializer metadata for the signaling protocol.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true,
    // RFC 8259 section 4: parsers disagree on which of two equal names counts, so a message with both is refused.
    AllowDuplicateProperties = false,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true
)]
[JsonSerializable(typeof(SignalingMessage))]
internal sealed partial class SignalingJsonContext : JsonSerializerContext;
