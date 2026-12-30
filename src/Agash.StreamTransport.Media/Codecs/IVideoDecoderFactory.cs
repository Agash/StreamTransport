using System.Buffers;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>Makes video decoders of one family.</summary>
public interface IVideoDecoderFactory
{
    /// <summary>How strongly this family is preferred; higher wins.</summary>
    int Rank { get; }

    /// <summary>The codec formats it can decode, for SDP.</summary>
    ImmutableArray<VideoCodecFormat> SupportedFormats { get; }

    /// <summary>What a decoder for a format would produce; null when it cannot decode it.</summary>
    /// <param name="format">The codec format.</param>
    /// <param name="output">What the consumer of decoded frames accepts.</param>
    /// <returns>The decoder's information, or null.</returns>
    VideoDecoderInfo? QueryCapabilities(VideoCodecFormat format, VideoConstraints output);

    /// <summary>Makes a decoder.</summary>
    /// <param name="format">The codec format.</param>
    /// <param name="output">What the consumer of decoded frames accepts.</param>
    /// <returns>The decoder.</returns>
    IVideoDecoder Create(VideoCodecFormat format, VideoConstraints output);
}
