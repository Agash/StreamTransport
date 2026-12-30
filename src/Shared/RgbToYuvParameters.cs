using System.Numerics;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Conversion;

/// <summary>What the RgbToYuv compute kernel takes, laid out alike for HLSL, GLSL and Metal.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct RgbToYuvParameters
{
    public uint OutWidth;
    public uint OutHeight;
    public uint ColourWidth;
    public uint ColourHeight;

    /// <summary>1: the right half carries the alpha; 2: the bottom half.</summary>
    public uint Pack;
    public uint Padding0;
    public uint Padding1;
    public uint Padding2;
    public Vector4 RowY;
    public Vector4 RowCb;
    public Vector4 RowCr;

    /// <summary>The picture inside the source image, in texels: left, top, width, height.</summary>
    public Vector4 Visible;

    /// <summary>The parameters of a conversion.</summary>
    /// <param name="output">The size written, packed alpha included.</param>
    /// <param name="alpha">Where the alpha goes.</param>
    /// <param name="colour">The colour written.</param>
    /// <param name="visible">The picture inside the source image.</param>
    /// <returns>The parameters.</returns>
    public static RgbToYuvParameters For(
        VideoSize output,
        AlphaLayout alpha,
        VideoColor colour,
        VideoRect visible
    )
    {
        (Vector4 y, Vector4 cb, Vector4 cr) = ColorConversion.RgbToYCbCr(colour);
        VideoSize colourSize = alpha.ColourSize(output);
        return new RgbToYuvParameters
        {
            OutWidth = (uint)output.Width,
            OutHeight = (uint)output.Height,
            ColourWidth = (uint)colourSize.Width,
            ColourHeight = (uint)colourSize.Height,
            Pack = alpha switch
            {
                AlphaLayout.PackSideBySide => 1u,
                AlphaLayout.PackStacked => 2u,
                _ => 0u,
            },
            RowY = y,
            RowCb = cb,
            RowCr = cr,
            Visible = new Vector4(visible.X, visible.Y, visible.Width, visible.Height),
        };
    }
}
