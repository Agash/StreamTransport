using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>Makes audio decoders of one family.</summary>
public interface IAudioDecoderFactory
{
    /// <summary>Gets how strongly this family is preferred; higher wins.</summary>
    int Rank { get; }

    /// <summary>Gets the codec formats it can decode, for SDP.</summary>
    ImmutableArray<AudioCodecFormat> SupportedFormats { get; }

    /// <summary>What a decoder for a format would produce; null when it cannot decode it.</summary>
    /// <param name="format">The codec format.</param>
    /// <returns>The decoder's information, or null.</returns>
    AudioDecoderInfo? QueryCapabilities(AudioCodecFormat format);

    /// <summary>Makes a decoder.</summary>
    /// <param name="format">The codec format.</param>
    /// <returns>The decoder.</returns>
    IAudioDecoder Create(AudioCodecFormat format);
}
