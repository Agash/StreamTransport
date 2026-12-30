using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

// What each encoder family is in FFmpeg terms: its encoder per codec, the device it runs on, how it
// takes each GPU storage without a CPU copy, and how strongly it is preferred on each platform.
internal sealed record BackendSpec(
    EncoderBackend Backend,
    ImmutableArray<(VideoCodecId Codec, string Encoder)> Encoders,
    FF.HardwareDeviceType? DeviceType,
    ImmutableArray<GpuInput> GpuInputs,
    int WindowsRank,
    int LinuxRank,
    int MacRank
)
{
    public bool IsHardware =>
        DeviceType is not null || Backend is EncoderBackend.MediaFoundation or EncoderBackend.Rkmpp;

    // The GPU storages the backend takes.
    public ImmutableArray<VideoStorageKind> GpuStorages => [.. GpuInputs.Select(StorageOf)];

    // Zero when the family does not exist on this platform.
    public int Rank
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                return WindowsRank;
            }

            if (OperatingSystem.IsLinux())
            {
                return LinuxRank;
            }

            return OperatingSystem.IsMacOS() ? MacRank : 0;
        }
    }

    // How the backend takes a storage, or null when it takes it only through memory.
    public GpuInput? InputFor(VideoStorageKind storage)
    {
        foreach (GpuInput input in GpuInputs)
        {
            if (StorageOf(input) == storage)
            {
                return input;
            }
        }

        return null;
    }

    public string? EncoderFor(VideoCodecId codec)
    {
        foreach ((VideoCodecId id, string name) in Encoders)
        {
            if (id == codec)
            {
                return name;
            }
        }

        return null;
    }

    private static VideoStorageKind StorageOf(GpuInput input) =>
        input switch
        {
            GpuInput.D3D12Texture => VideoStorageKind.D3D12,
            GpuInput.D3D11Texture => VideoStorageKind.D3D11,
            GpuInput.VulkanImport or GpuInput.VaapiMap => VideoStorageKind.DmaBuf,
            GpuInput.IOSurface => VideoStorageKind.IOSurface,
            _ => throw new ArgumentOutOfRangeException(nameof(input), input, message: null),
        };
}
