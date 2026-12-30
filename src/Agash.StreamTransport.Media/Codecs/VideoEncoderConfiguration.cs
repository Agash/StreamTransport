using System.Buffers;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>How an encoder is set up. The factory makes the backend choices.</summary>
/// <param name="Format">The codec and its parameters.</param>
/// <param name="Size">The picture size.</param>
/// <param name="Rate">The initial rate target.</param>
/// <param name="KeyframeInterval">The longest gap between keyframes; zero for none unless requested.</param>
/// <param name="Tuning">What rate control and latency are tuned for.</param>
/// <param name="Color">The colour the encoded stream signals; frames are converted to it if needed.</param>
/// <param name="Alpha">How the frames' alpha travels: <see cref="AlphaLayout.Layer"/> asks the encoder to code
/// it as the codec's alpha layer; otherwise the encoder codes colour only.</param>
public sealed record VideoEncoderConfiguration(
    VideoCodecFormat Format,
    VideoSize Size,
    RateTarget Rate,
    TimeSpan KeyframeInterval = default,
    EncodeTuning Tuning = EncodeTuning.Interactive,
    VideoColor Color = default,
    AlphaLayout Alpha = AlphaLayout.None
);
