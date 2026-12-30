using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>
/// The colour a V4L2 format describes. What it leaves at the default follows from its colorspace, as the kernel's
/// <c>V4L2_MAP_*_DEFAULT</c> macros map it.
/// </summary>
internal static class V4l2Color
{
    // enum v4l2_colorspace.
    private const uint Smpte170M = 1;
    private const uint Smpte240M = 2;
    private const uint Rec709 = 3;
    private const uint Bt470Bg = 6;
    private const uint Jpeg = 7;
    private const uint Srgb = 8;
    private const uint Bt2020 = 10;
    private const uint DciP3 = 12;

    /// <summary>The colour.</summary>
    /// <param name="colorspace">The <c>v4l2_colorspace</c>.</param>
    /// <param name="encoding">The <c>v4l2_ycbcr_encoding</c>.</param>
    /// <param name="quantization">The <c>v4l2_quantization</c>.</param>
    /// <param name="transfer">The <c>v4l2_xfer_func</c>.</param>
    /// <param name="format">The pixel format.</param>
    /// <returns>The colour, as far as the media model names it.</returns>
    public static VideoColor Of(
        uint colorspace,
        uint encoding,
        uint quantization,
        uint transfer,
        PixelFormat format
    )
    {
        bool rgb = format is PixelFormat.Bgra or PixelFormat.Rgba;
        return new VideoColor(
            rgb ? ColorMatrix.Identity : Matrix(colorspace, encoding),
            Range(colorspace, quantization, rgb),
            colorspace switch
            {
                Smpte170M or Smpte240M or Bt470Bg => ColorPrimaries.Bt601,
                Bt2020 => ColorPrimaries.Bt2020,
                _ => ColorPrimaries.Bt709,
            },
            Transfer(colorspace, transfer)
        );
    }

    // V4L2_YCBCR_ENC_601 1, 709 2, XV601 3, XV709 4, BT2020 6, BT2020_CONST_LUM 7.
    private static ColorMatrix Matrix(uint colorspace, uint encoding) =>
        encoding switch
        {
            1 or 3 => ColorMatrix.Bt601,
            2 or 4 => ColorMatrix.Bt709,
            6 or 7 => ColorMatrix.Bt2020,
            _ => colorspace switch
            {
                Rec709 or DciP3 => ColorMatrix.Bt709,
                Bt2020 => ColorMatrix.Bt2020,
                _ => ColorMatrix.Bt601,
            },
        };

    // V4L2_QUANTIZATION_FULL_RANGE 1, LIM_RANGE 2.
    private static ColorRange Range(uint colorspace, uint quantization, bool rgb) =>
        quantization switch
        {
            1 => ColorRange.Full,
            2 => ColorRange.Limited,
            _ => rgb || colorspace == Jpeg ? ColorRange.Full : ColorRange.Limited,
        };

    // V4L2_XFER_FUNC_709 1, SRGB 2, NONE 5, SMPTE2084 7.
    private static TransferFunction Transfer(uint colorspace, uint transfer) =>
        transfer switch
        {
            1 => TransferFunction.Bt709,
            2 => TransferFunction.Srgb,
            5 => TransferFunction.Linear,
            7 => TransferFunction.Pq,
            _ => colorspace is Srgb or Jpeg ? TransferFunction.Srgb : TransferFunction.Bt709,
        };
}
