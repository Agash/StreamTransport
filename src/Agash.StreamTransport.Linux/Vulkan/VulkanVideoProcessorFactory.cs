using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// Makes Vulkan compute processors on DMA-BUFs: BGRA or RGBA to NV12 at any size, packing alpha side
/// by side when asked, and NV12 to BGRA or RGBA, unpacking side-by-side alpha when asked. Frames stay
/// on the GPU they arrive on and leave finished, on DMA-BUFs in rows that VAAPI encoders, PipeWire
/// consumers and compositors import as they are.
/// </summary>
public sealed class VulkanVideoProcessorFactory : IVideoProcessorFactory
{
    private const string Name = "Vulkan compute";

    /// <inheritdoc/>
    public int Rank => 100;

    /// <inheritdoc/>
    public VideoProcessorInfo? QueryCapabilities(
        VideoStreamDescription input,
        VideoProcessing processing
    )
    {
        ArgumentNullException.ThrowIfNull(processing);
        VideoConstraints output = processing.Output;
        if (input.Storage == VideoStorageKind.Cpu)
        {
            return Upload(input, processing);
        }

        if (input.Storage != VideoStorageKind.DmaBuf)
        {
            return null;
        }

        // The work runs on the input's GPU; the result stays there as a DMA-BUF, or is read back for a consumer in
        // memory (a software encoder fed by a GPU source).
        VideoStorageKind storage;
        if (output.Storages.Contains(VideoStorageKind.DmaBuf))
        {
            if (
                !TakesLinear(output)
                || (output.Device is { } wanted && input.Device is { } actual && wanted != actual)
            )
            {
                return null;
            }

            storage = VideoStorageKind.DmaBuf;
        }
        else if (output.Storages.Contains(VideoStorageKind.Cpu))
        {
            storage = VideoStorageKind.Cpu;
        }
        else
        {
            return null;
        }

        return input.PixelFormat switch
        {
            PixelFormat.Bgra or PixelFormat.Rgba => ToNv12(
                input,
                processing,
                input.Device,
                storage
            ),
            PixelFormat.Nv12 => ToRgb(input, processing, storage),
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
        return new VulkanVideoProcessor(
            info,
            processing,
            VulkanEngine.For(
                input.Storage == VideoStorageKind.Cpu ? processing.Output.Device : input.Device
            )
        );
    }

    // The engine's DMA-BUFs are linear.
    private static bool TakesLinear(VideoConstraints output) =>
        output.DrmModifiers.IsDefaultOrEmpty
        || output.DrmModifiers.Contains(VulkanEngine.LinearModifier);

    // RGB in memory is uploaded and converted on the GPU the output names, for a consumer there (an application's
    // frames in memory on the way to a hardware encoder). A consumer in memory is left to a processor in memory, since a
    // round trip would wait for the GPU.
    private static VideoProcessorInfo? Upload(
        VideoStreamDescription input,
        VideoProcessing processing
    )
    {
        VideoConstraints output = processing.Output;
        return
            input.PixelFormat is PixelFormat.Bgra or PixelFormat.Rgba
            && output.Storages.Contains(VideoStorageKind.DmaBuf)
            && TakesLinear(output)
            ? ToNv12(input, processing, output.Device, VideoStorageKind.DmaBuf)
            : null;
    }

    // RGB to NV12, scaled, with its alpha packed beside or below the colour when asked for.
    private static VideoProcessorInfo? ToNv12(
        VideoStreamDescription input,
        VideoProcessing processing,
        GpuIdentity? device,
        VideoStorageKind storage
    )
    {
        // The colour itself must be even: 4:2:0 chroma averages 2x2 blocks, and an odd colour width would put a block
        // across the colour and alpha halves of a packed frame.
        VideoSize colour = processing.Size ?? input.Size;
        return
            processing.Alpha is AlphaLayout.UnpackSideBySide or AlphaLayout.UnpackStacked
            || !processing.Output.PixelFormats.Contains(PixelFormat.Nv12)
            || colour.Width % 2 != 0
            || colour.Height % 2 != 0
            ? null
            : Info(PixelFormat.Nv12, processing.Alpha.PackedSize(colour), device, storage);
    }

    // NV12 to RGB at its own size, with packed alpha put back.
    private static VideoProcessorInfo? ToRgb(
        VideoStreamDescription input,
        VideoProcessing processing,
        VideoStorageKind storage
    )
    {
        VideoSize colour = processing.Alpha.ColourSize(input.Size);
        if (processing.Alpha.IsPacked() || (processing.Size is { } size && size != colour))
        {
            return null;
        }

        foreach (PixelFormat format in processing.Output.PixelFormats)
        {
            if (format is PixelFormat.Bgra or PixelFormat.Rgba)
            {
                return Info(format, colour, input.Device, storage);
            }
        }

        return null;
    }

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
                storage == VideoStorageKind.DmaBuf ? device : null
            )
        );
}
