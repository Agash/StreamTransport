using System.Buffers;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>What a decoder produces.</summary>
/// <param name="ImplementationName">Which implementation, for logs.</param>
/// <param name="IsHardwareAccelerated">Whether it runs on a GPU or media engine.</param>
/// <param name="Output">The frames it produces.</param>
/// <param name="DecodesAlphaLayer">Whether it decodes the codec's alpha layer into frames with alpha.</param>
public sealed record VideoDecoderInfo(
    string ImplementationName,
    bool IsHardwareAccelerated,
    VideoConstraints Output,
    bool DecodesAlphaLayer = false
);
