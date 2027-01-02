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
    /// <summary>
    /// Gets or initializes the picture size the consumer shows whatever it is sent, as a webcam whose viewers have settled on
    /// one; null when it takes any size. Frames are scaled with <see cref="Fit"/>, and the consumer centres them.
    /// </summary>
    public VideoSize? Canvas { get; init; }

    /// <summary>CPU frames in the given formats.</summary>
    /// <param name="formats">The formats, most preferred first.</param>
    /// <returns>The constraints.</returns>
    public static VideoConstraints Cpu(params ImmutableArray<PixelFormat> formats) =>
        new([VideoStorageKind.Cpu], formats);

    /// <summary>
    /// The size a picture is given to the consumer in: as large as the canvas allows with its shape kept, in even numbers as
    /// 4:2:0 formats need; its own without a canvas.
    /// </summary>
    /// <param name="picture">The picture's size.</param>
    /// <returns>The size to scale it to.</returns>
    public VideoSize Fit(VideoSize picture)
    {
        if (Canvas is not { } canvas || picture.Width <= 0 || picture.Height <= 0)
        {
            return picture;
        }

        // Whichever side reaches the canvas first decides, compared without dividing.
        long across = (long)picture.Width * canvas.Height;
        long down = (long)picture.Height * canvas.Width;
        return across >= down
            ? new VideoSize(canvas.Width, Even(down / picture.Width, canvas.Height))
            : new VideoSize(Even(across / picture.Height, canvas.Width), canvas.Height);

        static int Even(long side, int limit) => Math.Clamp((int)(side & ~1L), 2, limit);
    }

    /// <summary>Whether a frame's storage and format are acceptable.</summary>
    /// <param name="storage">The storage.</param>
    /// <param name="format">The pixel format.</param>
    /// <returns>Whether the consumer takes it as it is.</returns>
    public bool Accepts(VideoStorage storage, PixelFormat format) =>
        Storages.Contains(storage.Kind)
        && PixelFormats.Contains(format)
        && (Device is null || storage.Device is null || storage.Device == Device);
}
