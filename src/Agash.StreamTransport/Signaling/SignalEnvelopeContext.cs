using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SignalEnvelope))]
internal sealed partial class SignalEnvelopeContext : JsonSerializerContext;
