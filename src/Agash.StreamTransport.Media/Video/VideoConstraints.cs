using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>
/// What a consumer accepts, stated before the first frame so the source can produce it directly: the
/// storages, formats and GPU it can take without a conversion.
/// </summary>
/// <param name="Storages">Storages accepted, most preferred first.</param>
/// <param name="PixelFormats">Pixel formats accepted, most preferred first.</param>
/// <param name="Device">The GPU a GPU frame must be on; null for any.</param>
/// <param name="DrmModifiers">DRM format modifiers accepted for DMA-BUF storage; empty for linear only.</param>
/// <param name="HeldFrames">
/// How many frames the consumer keeps past the call at most (a playout queue), which a producer with a
/// fixed pool of surfaces (a hardware decoder) allocates beyond its own needs.
/// </param>
public sealed record VideoConstraints(
    ImmutableArray<VideoStorageKind> Storages,
    ImmutableArray<PixelFormat> PixelFormats,
    GpuIdentity? Device = null,
    ImmutableArray<ulong> DrmModifiers = default,
    int HeldFrames = 0
)
{
    /// <summary>CPU frames in the given formats.</summary>
    /// <param name="formats">The formats, most preferred first.</param>
    /// <returns>The constraints.</returns>
    public static VideoConstraints Cpu(params ImmutableArray<PixelFormat> formats) =>
        new([VideoStorageKind.Cpu], formats);

    /// <summary>Whether a frame's storage and format are acceptable.</summary>
    /// <param name="storage">The storage.</param>
    /// <param name="format">The pixel format.</param>
    /// <returns>Whether the consumer takes it as it is.</returns>
    public bool Accepts(VideoStorage storage, PixelFormat format) =>
        Storages.Contains(storage.Kind)
        && PixelFormats.Contains(format)
        && (Device is null || storage.Device is null || storage.Device == Device);
}
