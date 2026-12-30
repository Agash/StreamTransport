using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

internal static class DecoderCatalog
{
    // Modern APIs first where there is a choice, as for encoders.
    public static ImmutableArray<DecoderSpec> All { get; } =
    [
        new(
            DecoderBackend.D3D12,
            FF.HardwareDeviceType.D3D12VA,
            [VideoStorageKind.D3D12],
            WindowsRank: 100,
            LinuxRank: 0,
            MacRank: 0
        ),
        new(
            DecoderBackend.D3D11,
            FF.HardwareDeviceType.D3D11VA,
            [VideoStorageKind.D3D11],
            WindowsRank: 90,
            LinuxRank: 0,
            MacRank: 0
        ),
        // On Linux VA-API comes first, for FFmpeg's sake rather than Vulkan Video's. Both drive the same
        // video engine, and Khronos's sample decoder reaches about VA-API's rate on RADV (850 against 905
        // frames a second), but FFmpeg's Vulkan decoder waits on the CPU for each released picture's
        // decode (ff_vk_decode_free_frame, from h264_frame_start), one frame after the other (357), and
        // its DMA-BUF export takes its readers' fences back with a submission per frame (191). Vulkan stays
        // the decoder where VA-API is missing, as on NVIDIA's own driver.
        new(
            DecoderBackend.Vulkan,
            FF.HardwareDeviceType.Vulkan,
            [VideoStorageKind.DmaBuf],
            WindowsRank: 70,
            LinuxRank: 90,
            MacRank: 0
        ),
        new(
            DecoderBackend.Vaapi,
            FF.HardwareDeviceType.Vaapi,
            [VideoStorageKind.DmaBuf],
            WindowsRank: 0,
            LinuxRank: 100,
            MacRank: 0
        ),
        new(
            DecoderBackend.VideoToolbox,
            FF.HardwareDeviceType.VideoToolbox,
            [VideoStorageKind.IOSurface],
            WindowsRank: 0,
            LinuxRank: 0,
            MacRank: 100
        ),
        new(
            DecoderBackend.Software,
            DeviceType: null,
            [],
            WindowsRank: 10,
            LinuxRank: 10,
            MacRank: 10
        ),
    ];

    public static DecoderSpec Get(DecoderBackend backend)
    {
        foreach (DecoderSpec spec in All)
        {
            if (spec.Backend == backend)
            {
                return spec;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(backend), backend, message: null);
    }
}
