using System.Diagnostics.CodeAnalysis;
using System.Runtime.Versioning;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>Makes the input that brings frames of a storage to a setup's encoder.</summary>
/// <param name="setup">The setup.</param>
/// <param name="logger">Logging.</param>
internal sealed partial class EncoderInputs(EncoderSetup setup, ILogger logger)
{
    /// <summary>Whether an encoder takes a pixel format from memory.</summary>
    /// <param name="codec">The encoder.</param>
    /// <param name="format">The format.</param>
    /// <returns>Whether it does.</returns>
    public static bool Takes(FF.Codec codec, FF.PixelFormat format)
    {
        ReadOnlySpan<FF.PixelFormat> formats = codec.PixelFormats;
        if (formats.IsEmpty)
        {
            return true;
        }

        foreach (FF.PixelFormat candidate in formats)
        {
            if (
                candidate == format
                || (format == FF.PixelFormat.Bgra && candidate == Formats.Bgr0)
                || (format == FF.PixelFormat.Rgba && candidate == Formats.Rgb0)
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Makes the input the backend declares for a frame's storage.</summary>
    /// <param name="frame">The first frame; later ones come the same way.</param>
    /// <returns>The input.</returns>
    /// <exception cref="NotSupportedException">The backend takes no such frames here.</exception>
    public EncoderInput For(in VideoFrame frame)
    {
        PixelFormat format = frame.Format.PixelFormat;
        VideoSize size = setup.Configuration.Size;
        if (frame.Storage.Kind == VideoStorageKind.Cpu)
        {
            return CpuInput(format, size);
        }

        return setup.Spec.InputFor(frame.Storage.Kind) switch
        {
            GpuInput.D3D12Texture
                when OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240)
                    && frame.Storage.TryGetValue(out D3D12Image d3d12) => new D3D12Input(
                d3d12,
                format,
                size
            ),
            GpuInput.D3D11Texture
                when OperatingSystem.IsWindowsVersionAtLeast(6, 1)
                    && frame.Storage.TryGetValue(out D3D11Image d3d11) => new D3D11Input(
                d3d11,
                format,
                size
            ),
            GpuInput.VulkanImport when OperatingSystem.IsLinux() => VulkanInput(format, size),
            GpuInput.VaapiMap when OperatingSystem.IsLinux() => VaapiInput(format, size),
            GpuInput.IOSurface when OperatingSystem.IsMacOS() => SurfaceInput(format, size),
            _ => throw new NotSupportedException(
                $"{setup.Spec.Backend} does not take {frame.Storage.Kind} frames on this platform."
            ),
        };
    }

    [LoggerMessage(
        EventId = 1003,
        Level = LogLevel.Information,
        Message = "{Encoder} cannot read DMA-BUFs with modifier 0x{Modifier:x16} in place on this GPU; each picture is copied on the GPU"
    )]
    private static partial void LogDmaBufCopied(ILogger logger, string encoder, ulong modifier);

    // System memory goes straight in when the encoder takes it, uploaded into the device's surfaces when it takes only
    // surfaces; a hardware encoder that takes system memory still runs on the GPU the factory chose.
    private EncoderInput CpuInput(PixelFormat format, VideoSize size)
    {
        if (setup.Spec.DeviceType is null)
        {
            return new SystemMemoryInput(format);
        }

        return Takes(setup.Codec, Formats.ToFFmpeg(format))
            ? OnDevice(device => new SystemMemoryInput(format, device))
            : OnDevice(device => new UploadInput(device, format, size));
    }

    [SupportedOSPlatform("linux")]
    private EncoderInput VulkanInput(PixelFormat format, VideoSize size) =>
        OnDevice(
            [SupportedOSPlatform("linux")]
            (device) =>
                new VulkanDmaBufInput(device, format, size, modifier =>
                    LogDmaBufCopied(logger, setup.Info.ImplementationName, modifier)
                )
        );

    [SupportedOSPlatform("linux")]
    private EncoderInput VaapiInput(PixelFormat format, VideoSize size) =>
        OnDevice([SupportedOSPlatform("linux")] (device) => new DmaBufInput(device, format, size));

    [SupportedOSPlatform("macos")]
    private EncoderInput SurfaceInput(PixelFormat format, VideoSize size) =>
        OnDevice(
            [SupportedOSPlatform("macos")]
            (device) => new IOSurfaceInput(device, format, size)
        );

    // An input owns the device it is made on, once it could be made.
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The input owns the device once it could be made; otherwise it is disposed here."
    )]
    private EncoderInput OnDevice(Func<FF.HardwareDevice, EncoderInput> make)
    {
        FF.HardwareDevice device = setup.Spec.DeviceType is { } type
            ? SharedDevices.Open(type, setup.Adapter)
            : throw new InvalidOperationException(
                $"{setup.Spec.Backend} encoders run on no device."
            );
        try
        {
            return make(device);
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }
}
