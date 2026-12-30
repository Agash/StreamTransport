using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>
/// Makes Direct3D 12 compute processors: RGB (BGRA or RGBA) to NV12 at any size, packing alpha side by
/// side when asked, and NV12 to RGB, unpacking side-by-side alpha when asked. Frames stay on the GPU
/// they arrive on.
/// </summary>
public sealed class D3D12VideoProcessorFactory : IVideoProcessorFactory
{
    private const string Name = "Direct3D 12 compute";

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
            VideoStorageKind.D3D12 => FromTexture(input, processing),
            _ => null,
        };
    }

    /// <inheritdoc/>
    public IVideoProcessor Create(VideoStreamDescription input, VideoProcessing processing) =>
        new D3D12VideoProcessor(
            QueryCapabilities(input, processing)
                ?? throw new ArgumentException(
                    $"{Name} cannot turn {input} into what was asked.",
                    nameof(processing)
                ),
            processing
        );

    // RGB in memory is uploaded, for a sink or encoder on the GPU: as it is (what a software decoder's frames,
    // converted, become on the way to Spout), or converted to NV12 there, packing its alpha (an application's
    // frames in memory on the way to NVENC). A consumer in memory is left to a processor in memory, since a
    // round trip through the GPU would wait for it.
    private static VideoProcessorInfo? FromMemory(
        VideoStreamDescription input,
        VideoProcessing processing
    )
    {
        VideoConstraints output = processing.Output;
        if (!IsRgb(input.PixelFormat) || OnGpu(output, output.Device) is not { } storage)
        {
            return null;
        }

        return
            storage == VideoStorageKind.D3D12
            && output.PixelFormats.Contains(input.PixelFormat)
            && processing.Alpha == AlphaLayout.None
            && (processing.Size is null || processing.Size == input.Size)
            ? Info(storage, input.PixelFormat, input.Size, output.Device)
            : ToYuv(input, processing, storage, output.Device);
    }

    // The work runs on the input's GPU; the result stays there, is shared into a native Direct3D 11 device there
    // (for NVENC and AMF), or is read back for a consumer in memory (a software encoder fed by a GPU source).
    private static VideoProcessorInfo? FromTexture(
        VideoStreamDescription input,
        VideoProcessing processing
    )
    {
        VideoConstraints output = processing.Output;
        if (
            OnGpu(output, input.Device) is { } onGpu
            && (output.Device is null || input.Device is null || output.Device == input.Device)
        )
        {
            return Convert(onGpu);
        }

        return output.Storages.Contains(VideoStorageKind.Cpu)
            ? Convert(VideoStorageKind.Cpu)
            : null;

        VideoProcessorInfo? Convert(VideoStorageKind storage)
        {
            if (IsRgb(input.PixelFormat))
            {
                return ToYuv(input, processing, storage, input.Device);
            }

            return input.PixelFormat == PixelFormat.Nv12 ? ToRgb(input, processing, storage) : null;
        }
    }

    private static VideoProcessorInfo? ToYuv(
        VideoStreamDescription input,
        VideoProcessing processing,
        VideoStorageKind storage,
        GpuIdentity? device
    )
    {
        // The colour itself must be even: 4:2:0 chroma averages 2x2 blocks, and an odd colour width would put a
        // block across the colour and alpha halves of a packed frame.
        VideoSize colour = processing.Size ?? input.Size;
        return
            processing.Output.PixelFormats.Contains(PixelFormat.Nv12)
            && processing.Alpha is not (AlphaLayout.UnpackSideBySide or AlphaLayout.UnpackStacked)
            && colour.Width % 2 == 0
            && colour.Height % 2 == 0
            ? Info(storage, PixelFormat.Nv12, processing.Alpha.PackedSize(colour), device)
            : null;
    }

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
            if (IsRgb(format))
            {
                return Info(storage, format, colour, input.Device);
            }
        }

        return null;
    }

    // Where a consumer takes frames on a GPU: in Direct3D 12 textures, or in a native Direct3D 11 device's.
    private static VideoStorageKind? OnGpu(VideoConstraints output, GpuIdentity? device)
    {
        if (output.Storages.Contains(VideoStorageKind.D3D12))
        {
            return VideoStorageKind.D3D12;
        }

        return
            output.Storages.Contains(VideoStorageKind.D3D11)
            && device is { } adapter
            && D3D11Bridge.IsAvailable(adapter)
            ? VideoStorageKind.D3D11
            : null;
    }

    private static bool IsRgb(PixelFormat format) => format is PixelFormat.Bgra or PixelFormat.Rgba;

    private static VideoProcessorInfo Info(
        VideoStorageKind storage,
        PixelFormat format,
        VideoSize size,
        GpuIdentity? device
    ) =>
        new(
            Name,
            IsHardwareAccelerated: true,
            new VideoStreamDescription(
                storage,
                format,
                size,
                storage == VideoStorageKind.Cpu ? null : device
            )
        );
}
