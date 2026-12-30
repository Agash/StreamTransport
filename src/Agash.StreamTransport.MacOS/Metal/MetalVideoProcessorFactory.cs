using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.MacOS.Metal;

/// <summary>
/// Makes Metal compute processors on IOSurfaces: BGRA to NV12 at any size, packing alpha
/// side by side when asked, and NV12 to BGRA, unpacking side-by-side alpha when asked. Frames stay on
/// the GPU they arrive on. A processor hands each result on when its GPU work completes, finished, so
/// nothing waits for the GPU: VideoToolbox and Syphon read IOSurfaces directly.
/// </summary>
/// <param name="loggerFactory">Where processors log work the GPU failed.</param>
public sealed class MetalVideoProcessorFactory(ILoggerFactory? loggerFactory = null)
    : IVideoProcessorFactory
{
    private const string Name = "Metal compute";

    private readonly ILoggerFactory _loggers = loggerFactory ?? NullLoggerFactory.Instance;

    /// <inheritdoc/>
    public int Rank => 100;

    /// <inheritdoc/>
    public VideoProcessorInfo? QueryCapabilities(
        VideoStreamDescription input,
        VideoProcessing processing
    )
    {
        ArgumentNullException.ThrowIfNull(processing);
        return input.Storage switch
        {
            VideoStorageKind.Cpu => FromMemory(input, processing),
            VideoStorageKind.IOSurface => FromSurface(input, processing),
            _ => null,
        };
    }

    /// <inheritdoc/>
    public IVideoProcessor Create(VideoStreamDescription input, VideoProcessing processing)
    {
        VideoProcessorInfo info = QueryCapabilities(input, processing)
            ?? throw new ArgumentException(
                $"{Name} cannot turn {input} into what was asked.",
                nameof(processing)
            );
        return new MetalVideoProcessor(
            info,
            processing,
            MetalEngine.For(input.Device ?? processing.Output.Device),
            _loggers.CreateLogger<MetalVideoProcessor>()
        );
    }

    // Frames in memory go onto a surface for a consumer on the GPU, as they are or converted there: a camera, a test
    // signal or an application's frames on the way to Syphon or VideoToolbox. A consumer in memory is left to a
    // processor in memory.
    private static VideoProcessorInfo? FromMemory(
        VideoStreamDescription input,
        VideoProcessing processing
    )
    {
        VideoConstraints output = processing.Output;
        if (!output.Storages.Contains(VideoStorageKind.IOSurface))
        {
            return null;
        }

        return
            input.PixelFormat is PixelFormat.Nv12 or PixelFormat.Bgra
            && output.PixelFormats.Contains(input.PixelFormat)
            && processing.Alpha == AlphaLayout.None
            && (processing.Size is null || processing.Size == input.Size)
            && (input.PixelFormat == PixelFormat.Bgra || IsEven(input.Size))
            ? Info(input.PixelFormat, input.Size, output.Device, VideoStorageKind.IOSurface)
            : Convert(input, processing, output.Device, VideoStorageKind.IOSurface);
    }

    // The work runs on the input's GPU; the result stays there as an IOSurface, or is read back for a consumer in
    // memory (a software encoder fed by a GPU source).
    private static VideoProcessorInfo? FromSurface(
        VideoStreamDescription input,
        VideoProcessing processing
    )
    {
        VideoConstraints output = processing.Output;
        if (output.Storages.Contains(VideoStorageKind.IOSurface))
        {
            return output.Device is { } wanted && input.Device is { } actual && wanted != actual
                ? null
                : Convert(input, processing, input.Device, VideoStorageKind.IOSurface);
        }

        return output.Storages.Contains(VideoStorageKind.Cpu)
            ? Convert(input, processing, input.Device, VideoStorageKind.Cpu)
            : null;
    }

    private static VideoProcessorInfo? Convert(
        VideoStreamDescription input,
        VideoProcessing processing,
        GpuIdentity? device,
        VideoStorageKind storage
    )
    {
        if (input.PixelFormat == PixelFormat.Bgra)
        {
            // The colour itself must be even: 4:2:0 chroma averages 2x2 blocks, and an odd colour width would put a
            // block across the colour and alpha halves of a packed frame.
            VideoSize size = processing.Size ?? input.Size;
            return
                processing.Output.PixelFormats.Contains(PixelFormat.Nv12)
                && processing.Alpha
                    is not (AlphaLayout.UnpackSideBySide or AlphaLayout.UnpackStacked)
                && IsEven(size)
                ? Info(PixelFormat.Nv12, processing.Alpha.PackedSize(size), device, storage)
                : null;
        }

        VideoSize colour = processing.Alpha.ColourSize(input.Size);
        return
            input.PixelFormat == PixelFormat.Nv12
            && processing.Output.PixelFormats.Contains(PixelFormat.Bgra)
            && !processing.Alpha.IsPacked()
            && (processing.Size is null || processing.Size == colour)
            && IsEven(input.Size)
            ? Info(PixelFormat.Bgra, colour, device, storage)
            : null;
    }

    private static bool IsEven(VideoSize size) => size.Width % 2 == 0 && size.Height % 2 == 0;

    private static VideoProcessorInfo Info(
        PixelFormat format,
        VideoSize size,
        GpuIdentity? device,
        VideoStorageKind storage
    ) =>
        new(
            Name,
            IsHardwareAccelerated: true,
            new VideoStreamDescription(
                storage,
                format,
                size,
                storage == VideoStorageKind.IOSurface ? device : null
            )
        );
}
