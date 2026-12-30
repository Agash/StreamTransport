using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

// What each decoder family is in FFmpeg terms.
internal sealed record DecoderSpec(
    DecoderBackend Backend,
    FF.HardwareDeviceType? DeviceType,
    ImmutableArray<VideoStorageKind> GpuStorages,
    int WindowsRank,
    int LinuxRank,
    int MacRank
)
{
    public int Rank =>
        OperatingSystem.IsWindows() ? WindowsRank
        : OperatingSystem.IsLinux() ? LinuxRank
        : OperatingSystem.IsMacOS() ? MacRank
        : 0;

    // FFmpeg's decoder for a codec: the built-in one, which every hardware API accelerates, except
    // AV1 in software, where dav1d is FFmpeg's fast decoder. Null for a codec this package lacks.
    public string? DecoderFor(VideoCodecId codec) =>
        codec == VideoCodecId.H264 ? "h264"
        : codec == VideoCodecId.H265 ? "hevc"
        : codec == VideoCodecId.AV1 ? (DeviceType is null ? "libdav1d" : "av1")
        : null;
}
