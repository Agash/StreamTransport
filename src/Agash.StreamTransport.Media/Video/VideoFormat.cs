using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>A frame's pixel format and geometry.</summary>
/// <param name="PixelFormat">The pixel layout.</param>
/// <param name="CodedSize">The buffer's size, which may exceed what is shown (alignment padding).</param>
/// <param name="VisibleRect">The part of the buffer that is the picture.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct VideoFormat(
    PixelFormat PixelFormat,
    VideoSize CodedSize,
    VideoRect VisibleRect
)
{
    /// <summary>Initializes a new instance of the <see cref="VideoFormat"/> struct: a format whose whole buffer is visible.</summary>
    /// <param name="pixelFormat">The pixel layout.</param>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    public VideoFormat(PixelFormat pixelFormat, int width, int height)
        : this(pixelFormat, new VideoSize(width, height), new VideoRect(0, 0, width, height)) { }
}
