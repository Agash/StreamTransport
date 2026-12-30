using System.Buffers;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>What an encoder takes and can do, so a pipeline can feed it without converting.</summary>
/// <param name="ImplementationName">Which implementation, for logs.</param>
/// <param name="IsHardwareAccelerated">Whether it runs on a GPU or media engine.</param>
/// <param name="Input">The frames it takes as they are.</param>
/// <param name="WidthAlignment">The multiple the width must be.</param>
/// <param name="HeightAlignment">The multiple the height must be.</param>
/// <param name="MaximumSize">The largest picture.</param>
/// <param name="RateChange">What <see cref="IVideoEncoder.Reconfigure"/> costs while it encodes.</param>
/// <param name="EncodesAlphaLayer">Whether it codes alpha as the codec's alpha layer when asked.</param>
public sealed record VideoEncoderInfo(
    string ImplementationName,
    bool IsHardwareAccelerated,
    VideoConstraints Input,
    int WidthAlignment,
    int HeightAlignment,
    VideoSize MaximumSize,
    RateChange RateChange,
    bool EncodesAlphaLayer = false
);
