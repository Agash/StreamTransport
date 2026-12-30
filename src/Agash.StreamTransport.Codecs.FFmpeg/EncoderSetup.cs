using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>What an encoder is opened as, however often it opens.</summary>
/// <param name="Spec">The backend.</param>
/// <param name="Codec">FFmpeg's encoder.</param>
/// <param name="Configuration">What the caller asked for; its rate is the first one.</param>
/// <param name="Info">What the encoder can do.</param>
/// <param name="Adapter">The GPU; null for the default one, or none.</param>
/// <param name="Options">The encoder's own options.</param>
/// <param name="ForcesKeyframes">Whether it honours a forced picture type.</param>
/// <param name="Ceiling">
/// The rate ceiling of an encoder with an alpha layer; null for every other, whose ceiling is its rate.
/// </param>
internal sealed record EncoderSetup(
    BackendSpec Spec,
    FF.Codec Codec,
    VideoEncoderConfiguration Configuration,
    VideoEncoderInfo Info,
    FF.GpuAdapter? Adapter,
    ImmutableDictionary<string, string> Options,
    bool ForcesKeyframes,
    AlphaLayerCeiling? Ceiling = null
)
{
    /// <summary>The rate control's buffer at a rate, in bits.</summary>
    /// <param name="bitsPerSecond">The rate.</param>
    /// <returns>The buffer.</returns>
    public int BufferSize(long bitsPerSecond) =>
        (int)
            Math.Min(
                int.MaxValue,
                bitsPerSecond * EncoderSettings.BufferSeconds(Configuration.Tuning)
            );
}
