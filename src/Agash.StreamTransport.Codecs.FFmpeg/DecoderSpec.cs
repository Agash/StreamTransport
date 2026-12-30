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

    // FFmpeg's decoder for a codec: the built-in one, which every hardware API accelerates, except
    // AV1 in software, where dav1d is FFmpeg's fast decoder. Null for a codec this package lacks.
    public string? DecoderFor(VideoCodecId codec)
    {
        if (codec == VideoCodecId.H264)
        {
            return "h264";
        }

        if (codec == VideoCodecId.H265)
        {
            return "hevc";
        }

        if (codec == VideoCodecId.AV1)
        {
            return DeviceType is null ? "libdav1d" : "av1";
        }

        return null;
    }
}
