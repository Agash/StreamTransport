using System.Collections.Immutable;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>What a probe found an encoder able to do on a GPU.</summary>
/// <param name="Formats">The formats it takes, most preferred first.</param>
/// <param name="MaximumSize">The largest picture.</param>
/// <param name="RateChange">What a rate change costs.</param>
/// <param name="ForcesKeyframes">Whether it honours a forced picture type.</param>
/// <param name="ConstrainedBaseline">Whether it encodes H.264 Constrained Baseline.</param>
internal sealed record EncoderAbilities(
    ImmutableArray<PixelFormat> Formats,
    VideoSize MaximumSize,
    RateChange RateChange,
    bool ForcesKeyframes,
    bool ConstrainedBaseline
);
