using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>How a frame's samples map to colours.</summary>
/// <param name="Matrix">The YUV to RGB matrix.</param>
/// <param name="Range">The sample range.</param>
/// <param name="Primaries">The colour primaries.</param>
/// <param name="Transfer">The transfer characteristic.</param>
/// <param name="ChromaSiting">Where chroma sits.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct VideoColor(
    ColorMatrix Matrix,
    ColorRange Range,
    ColorPrimaries Primaries,
    TransferFunction Transfer,
    ChromaSiting ChromaSiting = ChromaSiting.Unspecified
)
{
    /// <summary>Gets SDR BT.709 in video range, what cameras and screen capture produce for HD.</summary>
    public static VideoColor Bt709 { get; } =
        new(
            ColorMatrix.Bt709,
            ColorRange.Limited,
            ColorPrimaries.Bt709,
            TransferFunction.Bt709,
            ChromaSiting.Left
        );

    /// <summary>Gets sRGB, as desktop RGB content is.</summary>
    public static VideoColor Srgb { get; } =
        new(ColorMatrix.Identity, ColorRange.Full, ColorPrimaries.Bt709, TransferFunction.Srgb);

    /// <summary>
    /// The colour of this picture once converted to <paramref name="format"/>: the matrix and range
    /// change, the primaries and transfer stay, as a conversion leaves them. Within RGB, or within Y'CbCr,
    /// it is unchanged. RGB made Y'CbCr takes the BT.709 matrix in video range, which every decoder and
    /// WebRTC peer expects; an RGB tag on Y'CbCr samples has no meaning, and hardware decoders refuse
    /// streams that carry it. Y'CbCr made RGB is full range.
    /// </summary>
    /// <param name="format">The format the picture is converted to.</param>
    /// <returns>The colour the converted picture has.</returns>
    public VideoColor ConvertedTo(PixelFormat format)
    {
        bool rgb = Matrix == ColorMatrix.Identity;
        bool toRgb = format is PixelFormat.Bgra or PixelFormat.Rgba;
        // Yuva420 is Y'CbCr with an alpha plane: its colour converts as the Y'CbCr formats do.
        if (rgb == toRgb)
        {
            return this;
        }

        return toRgb
            ? this with
            {
                Matrix = ColorMatrix.Identity,
                Range = ColorRange.Full,
                ChromaSiting = ChromaSiting.Unspecified,
            }
            : this with
            {
                Matrix = ColorMatrix.Bt709,
                Range = ColorRange.Limited,
                ChromaSiting = ChromaSiting.Left,
            };
    }
}
