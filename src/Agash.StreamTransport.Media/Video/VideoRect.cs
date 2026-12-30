using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>A rectangle in pixels.</summary>
/// <param name="X">Left edge.</param>
/// <param name="Y">Top edge.</param>
/// <param name="Width">Width.</param>
/// <param name="Height">Height.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct VideoRect(int X, int Y, int Width, int Height)
{
    /// <summary>The whole of a size.</summary>
    /// <param name="size">The size.</param>
    /// <returns>The rectangle from the origin.</returns>
    public static VideoRect Of(VideoSize size) => new(0, 0, size.Width, size.Height);
}
