using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Windows.MediaFoundation;

/// <summary>The pictures a reader delivers.</summary>
/// <param name="Format">Their format.</param>
/// <param name="Color">Their colour.</param>
/// <param name="StatedStride">
/// The bytes from one row to the next in a buffer that does not say so itself, negative when the bottom row comes
/// first; null when the camera leaves it out.
/// </param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct MediaFoundationPicture(
    VideoFormat Format,
    VideoColor Color,
    int? StatedStride
)
{
    // RGB with its bottom row first: upright after a mirror and half a turn.
    private static readonly VideoOrientation _bottomUp = new(
        VideoRotation.Rotate180,
        Mirrored: true
    );

    /// <summary>Gets the bytes from one row to the next, for a buffer that does not say so itself.</summary>
    public int Stride =>
        StatedStride is { } stated and not 0
            ? stated
            : Format.CodedSize.Width
                * Format.PixelFormat switch
                {
                    PixelFormat.Yuy2 or PixelFormat.Uyvy => 2,
                    PixelFormat.Bgra or PixelFormat.Rgba => 4,
                    _ => 1,
                };

    /// <summary>A picture in memory as a frame.</summary>
    /// <param name="memory">The whole buffer.</param>
    /// <param name="pitch">The bytes from one row to the next, negative when the bottom row comes first.</param>
    /// <param name="timestamp">When it was captured.</param>
    /// <returns>The frame, over the buffer.</returns>
    public VideoFrame Frame(ReadOnlySpan<byte> memory, int pitch, MediaTimestamp timestamp)
    {
        int stride = Math.Abs(pitch);
        int luma = stride * Format.CodedSize.Height;
        return Format.PixelFormat switch
        {
            PixelFormat.Nv12 => VideoFrame.FromPlanes(
                Format,
                timestamp,
                memory[..luma],
                stride,
                memory.Slice(luma, luma / 2),
                stride,
                color: Color
            ),
            PixelFormat.I420 => VideoFrame.FromPlanes(
                Format,
                timestamp,
                memory[..luma],
                stride,
                memory.Slice(luma, luma / 4),
                stride / 2,
                memory.Slice(luma + (luma / 4), luma / 4),
                stride / 2,
                color: Color
            ),
            _ => VideoFrame.FromPlanes(
                Format,
                timestamp,
                memory[..luma],
                stride,
                color: Color,
                orientation: pitch < 0 ? _bottomUp : default
            ),
        };
    }
}
