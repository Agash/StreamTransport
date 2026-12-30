namespace Agash.StreamTransport.Media;

/// <summary>What a pixel format holds.</summary>
public static class PixelFormatExtensions
{
    /// <summary>Whether pictures in the format have an alpha channel.</summary>
    /// <param name="format">The format.</param>
    /// <returns>True for BGRA, RGBA and 4:2:0 with an alpha plane.</returns>
    public static bool HasAlpha(this PixelFormat format) =>
        format is PixelFormat.Bgra or PixelFormat.Rgba or PixelFormat.Yuva420;
}
