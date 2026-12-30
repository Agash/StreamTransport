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
    /// <param name="retainer">Who keeps it for a consumer that asks; without one it is copied.</param>
    /// <returns>The frame, over the buffer.</returns>
    public VideoFrame Frame(
        ReadOnlySpan<byte> memory,
        int pitch,
        MediaTimestamp timestamp,
        IVideoFrameRetainer? retainer = null
    )
    {
        int stride = Math.Abs(pitch);
        bool two = Format.PixelFormat is PixelFormat.Nv12 or PixelFormat.I420;
        bool three = Format.PixelFormat == PixelFormat.I420;
        int chroma = three ? stride / 2 : stride;
        return VideoFrame.FromPlanes(
            Format,
            timestamp,
            Plane(memory, pitch, 0),
            stride,
            two ? Plane(memory, pitch, 1) : default,
            two ? chroma : 0,
            three ? Plane(memory, pitch, 2) : default,
            three ? chroma : 0,
            color: Color,
            orientation: !two && pitch < 0 ? _bottomUp : default,
            retainer: retainer
        );
    }

    /// <summary>A plane of a picture in memory: the chroma follows the luma without a gap.</summary>
    /// <param name="memory">The whole buffer.</param>
    /// <param name="pitch">The bytes from one row to the next, negative when the bottom row comes first.</param>
    /// <param name="index">Which plane.</param>
    /// <returns>Its rows.</returns>
    public ReadOnlySpan<byte> Plane(ReadOnlySpan<byte> memory, int pitch, int index)
    {
        int luma = Math.Abs(pitch) * Format.CodedSize.Height;
        int chroma = Format.PixelFormat == PixelFormat.I420 ? luma / 4 : luma / 2;
        return index == 0 ? memory[..luma] : memory.Slice(luma + ((index - 1) * chroma), chroma);
    }
}
