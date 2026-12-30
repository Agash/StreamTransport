using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>A Linux DMA-BUF, whatever made it: PipeWire, V4L2, a DRM plane or a capture block.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct DmaBufImage : IEquatable<DmaBufImage>
{
    /// <summary><c>DRM_FORMAT_MOD_LINEAR</c>: rows one after another, which every importer takes.</summary>
    public const ulong LinearModifier = 0;

    private readonly DmaBufPlanes _planes;

    /// <summary>Initializes a new instance of the <see cref="DmaBufImage"/> struct: a DMA-BUF.</summary>
    /// <param name="planes">Its planes, at most four.</param>
    /// <param name="drmFormat">The DRM fourcc (<c>DRM_FORMAT_NV12</c> and so on).</param>
    /// <param name="modifier">The DRM format modifier.</param>
    /// <param name="device">The GPU it was allocated on; null when its producer does not say.</param>
    /// <param name="sync">Explicit synchronisation, when the producer uses it.</param>
    public DmaBufImage(
        ReadOnlySpan<DmaBufPlane> planes,
        uint drmFormat,
        ulong modifier,
        GpuIdentity? device,
        DrmSyncTimeline? sync = null
    )
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            planes.Length,
            VideoPlanes.MaximumPlanes,
            nameof(planes)
        );
        planes.CopyTo(_planes);
        PlaneCount = planes.Length;
        DrmFormat = drmFormat;
        Modifier = modifier;
        Device = device;
        Sync = sync;
    }

    /// <summary>Gets how many planes there are.</summary>
    public int PlaneCount { get; }

    /// <summary>Gets the DRM fourcc.</summary>
    public uint DrmFormat { get; }

    /// <summary>Gets the DRM format modifier.</summary>
    public ulong Modifier { get; }

    /// <summary>Gets the GPU it was allocated on; null when its producer does not say.</summary>
    public GpuIdentity? Device { get; }

    /// <summary>Gets explicit synchronisation, when the producer uses it.</summary>
    public DrmSyncTimeline? Sync { get; }

    /// <summary>A plane.</summary>
    /// <param name="index">Which.</param>
    /// <returns>The plane.</returns>
    public DmaBufPlane this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(
                (uint)index,
                (uint)PlaneCount,
                nameof(index)
            );
            return _planes[index];
        }
    }

    /// <summary>Whether two images are the same.</summary>
    /// <param name="left">One image.</param>
    /// <param name="right">The other.</param>
    /// <returns>Whether they are equal.</returns>
    public static bool operator ==(DmaBufImage left, DmaBufImage right) => left.Equals(right);

    /// <summary>Whether two images differ.</summary>
    /// <param name="left">One image.</param>
    /// <param name="right">The other.</param>
    /// <returns>Whether they differ.</returns>
    public static bool operator !=(DmaBufImage left, DmaBufImage right) => !left.Equals(right);

    /// <inheritdoc/>
    public bool Equals(DmaBufImage other)
    {
        if (
            PlaneCount != other.PlaneCount
            || DrmFormat != other.DrmFormat
            || Modifier != other.Modifier
            || Device != other.Device
            || Sync != other.Sync
        )
        {
            return false;
        }

        for (int i = 0; i < PlaneCount; i++)
        {
            if (_planes[i] != other._planes[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) =>
        obj is DmaBufImage other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() =>
        HashCode.Combine(
            PlaneCount,
            DrmFormat,
            Modifier,
            Device,
            Sync,
            PlaneCount > 0 ? _planes[0] : default
        );
}
