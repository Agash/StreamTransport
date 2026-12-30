using System.Runtime.CompilerServices;

namespace Agash.StreamTransport.Media;

/// <summary>How a frame's pixels are laid out in memory.</summary>
public enum PixelFormat
{
    /// <summary>8-bit 4:2:0: a Y plane, then interleaved U and V at half resolution. What encoders take.</summary>
    Nv12,

    /// <summary>10-bit 4:2:0 in 16-bit containers, laid out as <see cref="Nv12"/>.</summary>
    P010,

    /// <summary>8-bit 4:2:0: Y, U and V planes.</summary>
    I420,

    /// <summary>Packed 8-bit blue, green, red, alpha.</summary>
    Bgra,

    /// <summary>Packed 8-bit red, green, blue, alpha.</summary>
    Rgba,

    /// <summary>
    /// 8-bit 4:2:0 with alpha: Y, U and V planes as <see cref="I420"/>, then a full-resolution alpha
    /// plane. What a decoder of a codec's alpha layer produces and an encoder of one takes.
    /// </summary>
    Yuva420,

    /// <summary>
    /// Packed 8-bit 4:2:2 in Y0 U Y1 V order (YUYV): what most webcams and USB capture cards send
    /// uncompressed.
    /// </summary>
    Yuy2,

    /// <summary>Packed 8-bit 4:2:2 in U Y0 V Y1 order: what HDMI capture cards often send.</summary>
    Uyvy,
}
