using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>Makes audio encoders of one family.</summary>
public interface IAudioEncoderFactory
{
    /// <summary>Gets how strongly this family is preferred when several can do the job; higher wins.</summary>
    int Rank { get; }

    /// <summary>Gets the codec formats it can encode, for SDP.</summary>
    ImmutableArray<AudioCodecFormat> SupportedFormats { get; }

    /// <summary>What an encoder for a format would take; null when it cannot encode it.</summary>
    /// <param name="format">The codec format.</param>
    /// <returns>The encoder's information, or null.</returns>
    AudioEncoderInfo? QueryCapabilities(AudioCodecFormat format);

    /// <summary>Makes an encoder.</summary>
    /// <param name="configuration">How to set it up.</param>
    /// <returns>The encoder.</returns>
    IAudioEncoder Create(AudioEncoderConfiguration configuration);
}
