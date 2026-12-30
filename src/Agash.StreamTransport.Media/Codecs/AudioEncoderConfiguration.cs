using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>How an audio encoder is set up.</summary>
/// <param name="Format">The codec and its parameters.</param>
/// <param name="Input">The PCM the encoder is fed.</param>
/// <param name="BitsPerSecond">The initial target bit rate.</param>
/// <param name="FrameDuration">How much audio each packet carries; zero for the codec's default.</param>
/// <param name="Content">What the audio is.</param>
/// <param name="ExpectedLossPercent">
/// The packet loss to plan redundancy for, in percent; zero for none. Codecs without in-band redundancy
/// ignore it.
/// </param>
public sealed record AudioEncoderConfiguration(
    AudioCodecFormat Format,
    AudioFormat Input,
    int BitsPerSecond,
    TimeSpan FrameDuration = default,
    AudioContent Content = AudioContent.Music,
    int ExpectedLossPercent = 0
);
