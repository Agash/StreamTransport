using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace Agash.StreamTransport.Media;

/// <summary>
/// An audio codec with its format parameters, as SDP describes it with <c>a=fmtp</c>, by their SDP
/// names.
/// </summary>
/// <param name="Codec">The codec.</param>
/// <param name="Parameters">The format parameters.</param>
public sealed record AudioCodecFormat(
    AudioCodecId Codec,
    ImmutableSortedDictionary<string, string> Parameters
)
{
    /// <summary>Initializes a new instance of the <see cref="AudioCodecFormat"/> class: a codec with no parameters.</summary>
    /// <param name="codec">The codec.</param>
    public AudioCodecFormat(AudioCodecId codec)
        : this(codec, ImmutableSortedDictionary<string, string>.Empty) { }

    /// <inheritdoc/>
    public bool Equals([NotNullWhen(true)] AudioCodecFormat? other) =>
        other is not null
        && Codec == other.Codec
        && Parameters.Count == other.Parameters.Count
        && !Parameters.Except(other.Parameters).Any();

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Codec, Parameters.Count);
}
