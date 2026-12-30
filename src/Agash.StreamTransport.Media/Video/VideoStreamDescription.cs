using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>A stream of frames as a processor is fed them.</summary>
/// <param name="Storage">Where the frames are.</param>
/// <param name="PixelFormat">Their pixel format.</param>
/// <param name="Size">Their visible size.</param>
/// <param name="Device">The GPU they are on; null for CPU frames.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct VideoStreamDescription(
    VideoStorageKind Storage,
    PixelFormat PixelFormat,
    VideoSize Size,
    GpuIdentity? Device = null
);
