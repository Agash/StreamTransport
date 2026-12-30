using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>The PCM a codec takes as it is.</summary>
/// <param name="SampleRates">Sample rates, most preferred first.</param>
/// <param name="SampleFormats">Sample formats, most preferred first.</param>
/// <param name="MaximumChannels">The most channels.</param>
public sealed record AudioConstraints(
    ImmutableArray<int> SampleRates,
    ImmutableArray<SampleFormat> SampleFormats,
    int MaximumChannels
)
{
    /// <summary>Whether PCM in a format is taken as it is.</summary>
    /// <param name="format">The PCM format.</param>
    /// <returns>True when no conversion is needed.</returns>
    public bool Accepts(AudioFormat format) =>
        SampleRates.Contains(format.SampleRate)
        && SampleFormats.Contains(format.SampleFormat)
        && format.Channels >= 1
        && format.Channels <= MaximumChannels;
}
