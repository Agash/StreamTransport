using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace Agash.StreamTransport.Media;

/// <summary>
/// A video codec, named as RTP names it (<c>a=rtpmap</c>), compared without regard to case. The codecs
/// StreamTransport implements are properties; any other is named by the library that brings its
/// encoder, decoder and payload format.
/// </summary>
public readonly struct VideoCodecId : IEquatable<VideoCodecId>
{
    /// <summary>Initializes a new instance of the <see cref="VideoCodecId"/> struct: a codec by its RTP encoding name.</summary>
    /// <param name="name">The encoding name, such as <c>VP9</c>.</param>
    public VideoCodecId(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>Gets h.264 / AVC, the codec every WebRTC peer and WHIP client speaks.</summary>
    public static VideoCodecId H264 { get; } = new("H264");

    /// <summary>Gets h.265 / HEVC.</summary>
    public static VideoCodecId H265 { get; } = new("H265");

    /// <summary>Gets AV1.</summary>
    public static VideoCodecId AV1 { get; } = new("AV1");

    /// <summary>Gets the codecs StreamTransport implements.</summary>
    public static ImmutableArray<VideoCodecId> BuiltIn { get; } = [H264, H265, AV1];

    /// <summary>Gets the RTP encoding name; empty for a default value.</summary>
    public string Name => field ?? string.Empty;

    /// <summary>Whether two ids name the same codec.</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns>True when they are equal.</returns>
    public static bool operator ==(VideoCodecId left, VideoCodecId right) => left.Equals(right);

    /// <summary>Whether two ids name different codecs.</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns>True when they differ.</returns>
    public static bool operator !=(VideoCodecId left, VideoCodecId right) => !left.Equals(right);

    /// <inheritdoc/>
    public bool Equals(VideoCodecId other) =>
        string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) =>
        obj is VideoCodecId other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Name);

    /// <inheritdoc/>
    public override string ToString() => Name;
}
