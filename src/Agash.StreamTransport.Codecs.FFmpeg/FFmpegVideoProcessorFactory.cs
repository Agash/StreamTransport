using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// Makes CPU video processors on FFmpeg's swscale: pixel format, size and colour conversion between
/// frames in system memory, and side-by-side alpha packed and unpacked as the GPU processors do it
/// (alpha as video-range luma beside the colour, with neutral chroma). It ranks below every GPU
/// processor.
/// </summary>
public sealed class FFmpegVideoProcessorFactory : IVideoProcessorFactory
{
    private const string Name = "FFmpeg swscale";

    /// <inheritdoc/>
    public int Rank => 10;

    /// <inheritdoc/>
    public VideoProcessorInfo? QueryCapabilities(
        VideoStreamDescription input,
        VideoProcessing processing
    )
    {
        ArgumentNullException.ThrowIfNull(processing);
        if (
            input.Storage != VideoStorageKind.Cpu
            || processing.Alpha
                is not (
                    AlphaLayout.None
                    or AlphaLayout.PackSideBySide
                    or AlphaLayout.UnpackSideBySide
                    or AlphaLayout.PackStacked
                    or AlphaLayout.UnpackStacked
                )
            || !processing.Output.Storages.Contains(VideoStorageKind.Cpu)
            || !FF.Scaler.IsSupportedInput(Formats.ToFFmpeg(input.PixelFormat))
        )
        {
            return null;
        }

        if (processing.Alpha.IsPacked())
        {
            // Colour in, with or without alpha (an opaque source packs a fully opaque half, so the
            // negotiated layout holds whatever the source), an opaque 4:2:0 frame twice as wide or tall
            // out.
            VideoSize colour = processing.Size ?? input.Size;
            PixelFormat? packed = processing.Output.PixelFormats.FirstOrDefault(static f =>
                f is PixelFormat.Nv12 or PixelFormat.I420
            );
            return
                packed is PixelFormat.Nv12 or PixelFormat.I420
                && colour.Width % 2 == 0
                && colour.Height % 2 == 0
                ? Info(packed.Value, processing.Alpha.PackedSize(colour))
                : null;
        }

        if (processing.Alpha is AlphaLayout.UnpackSideBySide or AlphaLayout.UnpackStacked)
        {
            // An opaque packed frame in, the colour with its alpha out, half as wide or tall; each half
            // an even size, so no 4:2:0 block spans them.
            PixelFormat? unpacked = processing.Output.PixelFormats.FirstOrDefault(static f =>
                f.HasAlpha()
            );
            VideoSize colour = processing.Alpha.ColourSize(input.Size);
            return
                input.PixelFormat is PixelFormat.Nv12 or PixelFormat.I420
                && unpacked is { } format
                && format.HasAlpha()
                && colour.Width % 2 == 0
                && colour.Height % 2 == 0
                && (processing.Size is null || processing.Size == colour)
                ? Info(format, colour)
                : null;
        }

        foreach (PixelFormat format in processing.Output.PixelFormats)
        {
            if (FF.Scaler.IsSupportedOutput(Formats.ToFFmpeg(format)))
            {
                return Info(format, processing.Size ?? input.Size);
            }
        }

        return null;
    }

    /// <inheritdoc/>
    public IVideoProcessor Create(VideoStreamDescription input, VideoProcessing processing) =>
        new FFmpegVideoProcessor(
            QueryCapabilities(input, processing)
                ?? throw new ArgumentException(
                    $"{Name} cannot turn {input} into what was asked.",
                    nameof(processing)
                ),
            processing.Color,
            processing.Alpha
        );

    private static VideoProcessorInfo Info(PixelFormat format, VideoSize size) =>
        new(
            Name,
            IsHardwareAccelerated: false,
            new VideoStreamDescription(VideoStorageKind.Cpu, format, size)
        );
}
