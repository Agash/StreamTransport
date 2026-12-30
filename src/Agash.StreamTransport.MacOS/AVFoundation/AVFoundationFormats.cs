using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using AVFoundation;
using CoreMedia;
using CoreVideo;
using Foundation;

namespace Agash.StreamTransport.MacOS.AVFoundation;

/// <summary>What AVFoundation's formats and pixel buffers are in the media model.</summary>
internal static class AVFoundationFormats
{
    /// <summary>The modes of a camera whose pixel format the media model has.</summary>
    /// <param name="device">The camera.</param>
    /// <returns>Each once, in the camera's order.</returns>
    public static ImmutableArray<VideoInputMode> Modes(AVCaptureDevice device)
    {
        ImmutableArray<VideoInputMode>.Builder modes =
            ImmutableArray.CreateBuilder<VideoInputMode>();
        foreach (AVCaptureDeviceFormat format in device.Formats)
        {
            if (
                format.FormatDescription is not CMVideoFormatDescription description
                || ToMedia((CVPixelFormatType)description.MediaSubType) is not { } pixels
            )
            {
                continue;
            }

            CMVideoDimensions size = description.Dimensions;
            foreach (AVFrameRateRange range in format.VideoSupportedFrameRateRanges)
            {
                VideoInputMode mode = new(
                    pixels,
                    new VideoSize(size.Width, size.Height),
                    Math.Round(range.MaxFrameRate, 3)
                );
                if (!modes.Contains(mode))
                {
                    modes.Add(mode);
                }
            }
        }

        return modes.ToImmutable();
    }

    /// <summary>A camera's format for a mode.</summary>
    /// <param name="device">The camera.</param>
    /// <param name="mode">The mode.</param>
    /// <returns>The format, or null when the camera has none.</returns>
    public static AVCaptureDeviceFormat? Find(AVCaptureDevice device, VideoInputMode mode) =>
        device.Formats.FirstOrDefault(f =>
            f.FormatDescription is CMVideoFormatDescription d
            && ToMedia((CVPixelFormatType)d.MediaSubType) == mode.PixelFormat
            && d.Dimensions.Width == mode.Size.Width
            && d.Dimensions.Height == mode.Size.Height
            && (mode.FrameRate is not { } rate || FrameDuration(f, rate) is not null)
        );

    /// <summary>
    /// The frame duration for a rate, exactly as the format states it: a range's own duration at its ends (a rate
    /// rounded through seconds can fall just outside a 60-60 range), else one rate's worth.
    /// </summary>
    /// <param name="format">The format.</param>
    /// <param name="rate">Frames a second.</param>
    /// <returns>The duration, or null when the format does not run at the rate.</returns>
    public static CMTime? FrameDuration(AVCaptureDeviceFormat format, double rate)
    {
        foreach (AVFrameRateRange range in format.VideoSupportedFrameRateRanges)
        {
            if (Math.Abs(range.MaxFrameRate - rate) < 0.01)
            {
                return range.MinFrameDuration;
            }

            if (Math.Abs(range.MinFrameRate - rate) < 0.01)
            {
                return range.MaxFrameDuration;
            }

            if (range.MinFrameRate < rate && rate < range.MaxFrameRate)
            {
                return new CMTime(1000, (int)Math.Round(rate * 1000));
            }
        }

        return null;
    }

    /// <summary>The colour a pixel buffer says it is in; BT.709 for what it leaves out.</summary>
    /// <param name="buffer">The buffer.</param>
    /// <returns>The colour.</returns>
    public static VideoColor Color(CVPixelBuffer buffer)
    {
        CVPixelFormatType format = buffer.PixelFormatType;
        if (format == CVPixelFormatType.CV32BGRA)
        {
            return VideoColor.Srgb;
        }

        return new VideoColor(
            Attachment(buffer, CVImageBuffer.YCbCrMatrixKey) is { } matrix
                ? CVImageBufferYCbCrMatrixExtensions.GetValue(matrix) switch
                {
                    CVImageBufferYCbCrMatrix.ItuR601_4 => ColorMatrix.Bt601,
                    CVImageBufferYCbCrMatrix.ItuR2020 => ColorMatrix.Bt2020,
                    _ => ColorMatrix.Bt709,
                }
                : ColorMatrix.Bt709,
            format == CVPixelFormatType.CV420YpCbCr8BiPlanarFullRange
                ? ColorRange.Full
                : ColorRange.Limited,
            Attachment(buffer, CVImageBuffer.ColorPrimariesKey) is { } primaries
                ? CVImageBufferColorPrimariesExtensions.GetValue(primaries) switch
                {
                    CVImageBufferColorPrimaries.SmpteC or CVImageBufferColorPrimaries.Ebu3213 =>
                        ColorPrimaries.Bt601,
                    CVImageBufferColorPrimaries.ItuR2020 => ColorPrimaries.Bt2020,
                    _ => ColorPrimaries.Bt709,
                }
                : ColorPrimaries.Bt709,
            Attachment(buffer, CVImageBuffer.TransferFunctionKey) is { } transfer
                ? CVImageBufferTransferFunctionExtensions.GetValue(transfer) switch
                {
                    CVImageBufferTransferFunction.SRgb => TransferFunction.Srgb,
                    CVImageBufferTransferFunction.Linear => TransferFunction.Linear,
                    CVImageBufferTransferFunction.SmpteST2084PQ => TransferFunction.Pq,
                    CVImageBufferTransferFunction.ItuR2100Hlg => TransferFunction.Hlg,
                    _ => TransferFunction.Bt709,
                }
                : TransferFunction.Bt709
        );
    }

    /// <summary>The pixel format of a Core Video one.</summary>
    /// <param name="format">The Core Video format.</param>
    /// <returns>The format, or null when the media model has none for it.</returns>
    public static PixelFormat? ToMedia(CVPixelFormatType format) =>
        format switch
        {
            CVPixelFormatType.CV420YpCbCr8BiPlanarVideoRange
            or CVPixelFormatType.CV420YpCbCr8BiPlanarFullRange => PixelFormat.Nv12,
            CVPixelFormatType.CV422YpCbCr8_yuvs => PixelFormat.Yuy2,
            CVPixelFormatType.CV422YpCbCr8 => PixelFormat.Uyvy,
            CVPixelFormatType.CV32BGRA => PixelFormat.Bgra,
            _ => null,
        };

    private static NSString? Attachment(CVPixelBuffer buffer, NSString key) =>
        buffer.GetAttachment<NSString>(key, out _);
}
