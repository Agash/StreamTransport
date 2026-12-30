using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>An opaque peer identifier minted by the router on join. Serializes as a bare JSON number.</summary>
[JsonConverter(typeof(PeerIdJsonConverter))]
public readonly record struct PeerId(long Value)
{
    /// <inheritdoc/>
    public override string ToString() =>
        Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
