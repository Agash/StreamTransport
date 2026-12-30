using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>The plane layout of a CPU frame.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct PlaneLayout : IEquatable<PlaneLayout>
{
    private readonly VideoPlanes _planes;

    /// <summary>Initializes a new instance of the <see cref="PlaneLayout"/> struct: a layout of the given planes.</summary>
    /// <param name="planes">The planes, at most <see cref="VideoPlanes.MaximumPlanes"/>.</param>
    public PlaneLayout(ReadOnlySpan<VideoPlane> planes)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            planes.Length,
            VideoPlanes.MaximumPlanes,
            nameof(planes)
        );
        Count = planes.Length;
        planes.CopyTo(_planes);
    }

    /// <summary>Gets how many planes there are.</summary>
    public int Count { get; }

    /// <summary>A plane.</summary>
    /// <param name="index">Which.</param>
    /// <returns>The plane.</returns>
    public VideoPlane this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(
                (uint)index,
                (uint)Count,
                nameof(index)
            );
            return _planes[index];
        }
    }

    /// <summary>Whether two layouts are the same.</summary>
    /// <param name="left">One layout.</param>
    /// <param name="right">The other.</param>
    /// <returns>Whether they are equal.</returns>
    public static bool operator ==(PlaneLayout left, PlaneLayout right) => left.Equals(right);

    /// <summary>Whether two layouts differ.</summary>
    /// <param name="left">One layout.</param>
    /// <param name="right">The other.</param>
    /// <returns>Whether they differ.</returns>
    public static bool operator !=(PlaneLayout left, PlaneLayout right) => !left.Equals(right);

    /// <summary>The tightly packed layout of a format: planes back to back, rows without padding.</summary>
    /// <param name="format">The pixel format.</param>
    /// <param name="size">The coded size.</param>
    /// <returns>The layout.</returns>
    public static PlaneLayout Packed(PixelFormat format, VideoSize size)
    {
        int w = size.Width;
        int h = size.Height;
        return format switch
        {
            PixelFormat.Nv12 => new PlaneLayout([new(0, w), new(w * h, w)]),
            PixelFormat.P010 => new PlaneLayout([new(0, 2 * w), new(2 * w * h, 2 * w)]),
            PixelFormat.I420 => new PlaneLayout([
                new(0, w),
                new(w * h, w / 2),
                new((w * h) + (w / 2 * (h / 2)), w / 2),
            ]),
            PixelFormat.Yuva420 => new PlaneLayout([
                new(0, w),
                new(w * h, w / 2),
                new((w * h) + (w / 2 * (h / 2)), w / 2),
                new((w * h) + (2 * (w / 2) * (h / 2)), w),
            ]),
            PixelFormat.Bgra or PixelFormat.Rgba => new PlaneLayout([new(0, 4 * w)]),
            PixelFormat.Yuy2 or PixelFormat.Uyvy => new PlaneLayout([new(0, 2 * w)]),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, message: null),
        };
    }

    /// <summary>How many planes a format has.</summary>
    /// <param name="format">The pixel format.</param>
    /// <returns>The plane count.</returns>
    public static int PlaneCount(PixelFormat format) =>
        format switch
        {
            PixelFormat.Nv12 or PixelFormat.P010 => 2,
            PixelFormat.I420 => 3,
            PixelFormat.Yuva420 => 4,
            PixelFormat.Bgra or PixelFormat.Rgba or PixelFormat.Yuy2 or PixelFormat.Uyvy => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, message: null),
        };

    /// <summary>How many rows a plane of a format has: half the height for 4:2:0 chroma.</summary>
    /// <param name="format">The pixel format.</param>
    /// <param name="plane">The plane.</param>
    /// <param name="height">The coded height.</param>
    /// <returns>The row count.</returns>
    public static int PlaneRows(PixelFormat format, int plane, int height) =>
        IsChroma(format, plane) ? (height + 1) / 2 : height;

    /// <summary>Whether a plane of a format is subsampled chroma: half the width and height.</summary>
    /// <param name="format">The pixel format.</param>
    /// <param name="plane">The plane.</param>
    /// <returns>Whether it is a chroma plane of a 4:2:0 format.</returns>
    public static bool IsChroma(PixelFormat format, int plane) =>
        format switch
        {
            PixelFormat.Nv12 or PixelFormat.P010 or PixelFormat.I420 => plane > 0,
            PixelFormat.Yuva420 => plane is 1 or 2,
            _ => false,
        };

    /// <summary>Where a visible picture starts in a plane.</summary>
    /// <param name="format">The pixel format.</param>
    /// <param name="plane">The plane.</param>
    /// <param name="visible">The visible picture, in luma samples.</param>
    /// <returns>The bytes to its left in a row, and the rows above it.</returns>
    public static (int Bytes, int Rows) Origin(PixelFormat format, int plane, VideoRect visible)
    {
        bool chroma = IsChroma(format, plane);
        int bytes = format switch
        {
            // Interleaved chroma has two samples for every two of luma.
            PixelFormat.Nv12 => visible.X,
            PixelFormat.P010 or PixelFormat.Yuy2 or PixelFormat.Uyvy => 2 * visible.X,
            PixelFormat.I420 or PixelFormat.Yuva420 => chroma ? visible.X / 2 : visible.X,
            PixelFormat.Bgra or PixelFormat.Rgba => 4 * visible.X,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, message: null),
        };
        return (bytes, chroma ? visible.Y / 2 : visible.Y);
    }

    /// <summary>The bytes a tightly packed frame of a format takes.</summary>
    /// <param name="format">The pixel format.</param>
    /// <param name="size">The coded size.</param>
    /// <returns>The size in bytes.</returns>
    public static int PackedSize(PixelFormat format, VideoSize size) =>
        format switch
        {
            PixelFormat.Nv12 or PixelFormat.I420 => size.Width * size.Height * 3 / 2,
            PixelFormat.Yuva420 => size.Width * size.Height * 5 / 2,
            PixelFormat.P010 => size.Width * size.Height * 3,
            PixelFormat.Bgra or PixelFormat.Rgba => size.Width * size.Height * 4,
            PixelFormat.Yuy2 or PixelFormat.Uyvy => size.Width * size.Height * 2,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, message: null),
        };

    /// <inheritdoc/>
    public bool Equals(PlaneLayout other)
    {
        if (Count != other.Count)
        {
            return false;
        }

        for (int i = 0; i < Count; i++)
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
        obj is PlaneLayout other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        HashCode hash = default;
        hash.Add(Count);
        for (int i = 0; i < Count; i++)
        {
            hash.Add(_planes[i]);
        }

        return hash.ToHashCode();
    }
}
