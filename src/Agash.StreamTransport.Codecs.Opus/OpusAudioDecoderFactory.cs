using System.Collections.Immutable;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Codecs.Opus;

/// <summary>Makes <see cref="OpusAudioDecoder"/>s.</summary>
public sealed class OpusAudioDecoderFactory : IAudioDecoderFactory
{
    private static readonly AudioDecoderInfo _info = new(
        "libopus",
        new AudioFormat(SampleFormat.F32, 48_000, 2)
    );

    /// <inheritdoc/>
    public int Rank => 100;

    /// <inheritdoc/>
    public ImmutableArray<AudioCodecFormat> SupportedFormats { get; } =
    [new AudioCodecFormat(AudioCodecId.Opus)];

    /// <inheritdoc/>
    public AudioDecoderInfo? QueryCapabilities(AudioCodecFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        return format.Codec == AudioCodecId.Opus ? _info : null;
    }

    /// <inheritdoc/>
    public IAudioDecoder Create(AudioCodecFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        return format.Codec == AudioCodecId.Opus
            ? new OpusAudioDecoder()
            : throw new ArgumentException(
                $"This factory decodes Opus; the format is {format.Codec}.",
                nameof(format)
            );
    }
}
