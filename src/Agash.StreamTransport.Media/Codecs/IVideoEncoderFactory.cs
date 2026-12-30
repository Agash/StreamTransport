using System.Buffers;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>
/// Makes video encoders of one family (a vendor's hardware, a platform API, a software library). A
/// pipeline asks every registered factory and takes the best ranked one that can do what it needs.
/// </summary>
public interface IVideoEncoderFactory
{
    /// <summary>How strongly this family is preferred when several can do the job; higher wins.</summary>
    int Rank { get; }

    /// <summary>The codec formats it can encode, for SDP.</summary>
    ImmutableArray<VideoCodecFormat> SupportedFormats { get; }

    /// <summary>What an encoder for a format would take, probed without keeping it; null when it cannot encode it.</summary>
    /// <param name="format">The codec format.</param>
    /// <param name="device">The GPU the input will be on; null for any.</param>
    /// <returns>The encoder's information, or null.</returns>
    VideoEncoderInfo? QueryCapabilities(VideoCodecFormat format, GpuIdentity? device);

    /// <summary>Makes an encoder.</summary>
    /// <param name="configuration">How to set it up.</param>
    /// <param name="device">The GPU its input will be on; null for any.</param>
    /// <returns>The encoder.</returns>
    IVideoEncoder Create(VideoEncoderConfiguration configuration, GpuIdentity? device);
}
