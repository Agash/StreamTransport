using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.MediaFoundation;

/// <summary>What a Media Foundation media type says, in the media model's terms.</summary>
/// <param name="type">The media type, borrowed.</param>
internal readonly ref struct MediaFoundationType(ComPtr<IMFMediaType> type)
{
    /// <summary>Gets the picture's format, size and rate; null for a format the media model does not have.</summary>
    public VideoInputMode? Mode
    {
        get
        {
            Guid subtype;
            ulong size;
            ulong rate;

            // SAFETY: the calls fill in what they are given.
            unsafe
            {
                type.Object.GetGUID(NativeMethods.MF_MT_SUBTYPE, &subtype);
                if (FormatOf(subtype) is not { } format)
                {
                    return null;
                }

                type.Object.GetUINT64(NativeMethods.MF_MT_FRAME_SIZE, &size);
                type.Object.GetUINT64(NativeMethods.MF_MT_FRAME_RATE, &rate);
                (uint numerator, uint denominator) = ((uint)(rate >> 32), (uint)rate);
                return new VideoInputMode(
                    format,
                    new VideoSize((int)(size >> 32), (int)(uint)size),
                    denominator == 0
                        ? 30
                        : Math.Round((double)numerator / denominator, 3, MidpointRounding.ToEven)
                );
            }
        }
    }

    /// <summary>
    /// Gets the bytes from one row to the next in a buffer that does not say so itself, negative when the bottom row
    /// comes first; null when the type leaves it out.
    /// </summary>
    public int? Stride => (int?)Number(NativeMethods.MF_MT_DEFAULT_STRIDE);

    /// <summary>The colour the type states, with the defaults for what it leaves out.</summary>
    /// <param name="format">The picture's format.</param>
    /// <returns>The colour.</returns>
    public VideoColor Color(PixelFormat format)
    {
        bool rgb = format is PixelFormat.Bgra or PixelFormat.Rgba;
        var matrix = (MFVideoTransferMatrix)(Number(NativeMethods.MF_MT_YUV_MATRIX) ?? 0);
        var range = (MFNominalRange)(Number(NativeMethods.MF_MT_VIDEO_NOMINAL_RANGE) ?? 0);
        return new VideoColor(
            rgb
                ? ColorMatrix.Identity
                : matrix switch
                {
                    MFVideoTransferMatrix.MFVideoTransferMatrix_BT709 => ColorMatrix.Bt709,
                    MFVideoTransferMatrix.MFVideoTransferMatrix_BT2020_10
                    or MFVideoTransferMatrix.MFVideoTransferMatrix_BT2020_12 => ColorMatrix.Bt2020,
                    _ => ColorMatrix.Bt601,
                },
            range switch
            {
                MFNominalRange.MFNominalRange_0_255 => ColorRange.Full,
                MFNominalRange.MFNominalRange_16_235 => ColorRange.Limited,
                _ => rgb ? ColorRange.Full : ColorRange.Limited,
            },
            ColorPrimaries.Bt709,
            rgb ? TransferFunction.Srgb : TransferFunction.Bt709
        );
    }

    private static PixelFormat? FormatOf(Guid subtype)
    {
        if (subtype == NativeMethods.MFVideoFormat_NV12)
        {
            return PixelFormat.Nv12;
        }

        if (subtype == NativeMethods.MFVideoFormat_YUY2)
        {
            return PixelFormat.Yuy2;
        }

        if (subtype == NativeMethods.MFVideoFormat_UYVY)
        {
            return PixelFormat.Uyvy;
        }

        if (subtype == NativeMethods.MFVideoFormat_I420)
        {
            return PixelFormat.I420;
        }

        return subtype == NativeMethods.MFVideoFormat_ARGB32 ? PixelFormat.Bgra : null;
    }

    // A number a media type may leave out.
    private uint? Number(in Guid key)
    {
        uint value;

        // SAFETY: the call fills in the number.
        unsafe
        {
            return type.Object.GetUINT32(key, &value).Failed ? null : value;
        }
    }
}
