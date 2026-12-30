using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// A family of FFmpeg video decoders: FFmpeg's decoder for the codec, accelerated by one hardware API,
/// or in software. Each family is a separate <see cref="FFmpegVideoDecoderFactory"/>.
/// </summary>
public enum DecoderBackend
{
    /// <summary>Direct3D 12 Video Decode (Windows), producing Direct3D 12 textures.</summary>
    D3D12,

    /// <summary>Direct3D 11 Video Acceleration (Windows), producing Direct3D 11 textures.</summary>
    D3D11,

    /// <summary>Vulkan Video, producing Vulkan images, shared as DMA-BUFs on Linux.</summary>
    Vulkan,

    /// <summary>VA-API (Linux), producing surfaces shared as DMA-BUFs.</summary>
    Vaapi,

    /// <summary>VideoToolbox (macOS), producing IOSurfaces.</summary>
    VideoToolbox,

    /// <summary>Software decoding into system memory.</summary>
    Software,
}
