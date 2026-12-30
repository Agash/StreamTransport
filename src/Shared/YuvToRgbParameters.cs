using System.Numerics;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Conversion;

/// <summary>What the YuvToRgb compute kernel takes, laid out alike for HLSL, GLSL and Metal.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct YuvToRgbParameters
{
    public uint OutWidth;
    public uint OutHeight;

    /// <summary>1: the alpha is the right half's luma; 2: the bottom half's.</summary>
    public uint Unpack;

    /// <summary>1: red and blue are swapped, for BGRA written through an RGBA view.</summary>
    public uint SwapRedBlue;

    /// <summary>Where the picture starts in the source planes, in luma samples; even both ways.</summary>
    public uint Left;
    public uint Top;
    public uint Padding0;
    public uint Padding1;
    public Vector4 LumaScale;
    public Vector4 RowR;
    public Vector4 RowG;
    public Vector4 RowB;

    /// <summary>The parameters of a conversion.</summary>
    /// <param name="output">The size written.</param>
    /// <param name="alpha">Where the alpha comes from.</param>
    /// <param name="colour">The colour read; BT.709 where it names no matrix.</param>
    /// <param name="visible">The picture inside the source image.</param>
    /// <param name="swapRedBlue">Whether red and blue are swapped.</param>
    /// <returns>The parameters.</returns>
    public static YuvToRgbParameters For(
        VideoSize output,
        AlphaLayout alpha,
        VideoColor colour,
        VideoRect visible,
        bool swapRedBlue = false
    )
    {
        VideoColor source =
            colour.Matrix == ColorMatrix.Unspecified
                ? VideoColor.Bt709 with
                {
                    Range = colour.Range,
                }
                : colour;
        (float offset, float scale, Vector4 r, Vector4 g, Vector4 b) = ColorConversion.YCbCrToRgb(
            source
        );
        return new YuvToRgbParameters
        {
            OutWidth = (uint)output.Width,
            OutHeight = (uint)output.Height,
            Unpack = alpha switch
            {
                AlphaLayout.UnpackSideBySide => 1u,
                AlphaLayout.UnpackStacked => 2u,
                _ => 0u,
            },
            SwapRedBlue = swapRedBlue ? 1u : 0u,
            Left = (uint)visible.X,
            Top = (uint)visible.Y,
            LumaScale = new Vector4(offset, scale, ColorConversion.ChromaCentre, 0),
            RowR = r,
            RowG = g,
            RowB = b,
        };
    }
}
