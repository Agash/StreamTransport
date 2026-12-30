using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace Agash.StreamTransport.Media;

/// <summary>
/// An audio codec, named as RTP names it (<c>a=rtpmap</c>), compared without regard to case. The codecs
/// StreamTransport implements are properties; any other is named by the library that brings its
/// encoder, decoder and payload format.
/// </summary>
public readonly struct AudioCodecId : IEquatable<AudioCodecId>
{
    /// <summary>Initializes a new instance of the <see cref="AudioCodecId"/> struct: a codec by its RTP encoding name.</summary>
    /// <param name="name">The encoding name, such as <c>G722</c>.</param>
    public AudioCodecId(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>Gets opus.</summary>
    public static AudioCodecId Opus { get; } = new("opus");

    /// <summary>Gets the codecs StreamTransport implements.</summary>
    public static ImmutableArray<AudioCodecId> BuiltIn { get; } = [Opus];

    /// <summary>Gets the RTP encoding name; empty for a default value.</summary>
    public string Name => field ?? string.Empty;

    /// <summary>Whether two ids name the same codec.</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns>True when they are equal.</returns>
    public static bool operator ==(AudioCodecId left, AudioCodecId right) => left.Equals(right);

    /// <summary>Whether two ids name different codecs.</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns>True when they differ.</returns>
    public static bool operator !=(AudioCodecId left, AudioCodecId right) => !left.Equals(right);

    /// <inheritdoc/>
    public bool Equals(AudioCodecId other) =>
        string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) =>
        obj is AudioCodecId other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Name);

    /// <inheritdoc/>
    public override string ToString() => Name;
}
