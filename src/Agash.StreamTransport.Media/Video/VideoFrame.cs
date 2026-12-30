using System.Globalization;

namespace Agash.StreamTransport.Media;

/// <summary>
/// A video frame, borrowed: valid only for the call it is passed to. Being a <c>ref struct</c>, it cannot
/// be stored in a field or captured by a lambda. Frames are handed out through synchronous calls, which
/// cannot await; one an application builds over its own buffers lives as long as they do. A consumer that
/// needs the frame later calls <see cref="Retain"/>, which returns an owning <see cref="VideoFrameLease"/>.
/// </summary>
public readonly ref struct VideoFrame
{
    private readonly ReadOnlySpan<byte> _plane0;
    private readonly ReadOnlySpan<byte> _plane1;
    private readonly ReadOnlySpan<byte> _plane2;
    private readonly ReadOnlySpan<byte> _plane3;
    private readonly IVideoFrameRetainer? _retainer;

    /// <summary>Initializes a new instance of the <see cref="VideoFrame"/> struct: a frame in GPU memory, or in CPU memory as one buffer laid out as its storage says.</summary>
    /// <param name="storage">Where the pixels are.</param>
    /// <param name="format">The pixel format and geometry.</param>
    /// <param name="timestamp">When the frame was made.</param>
    /// <param name="cpuData">
    /// The pixels, for <see cref="VideoStorageKind.Cpu"/> storage: every plane of the
    /// <see cref="CpuImage.Planes"/> layout, at its offset.
    /// </param>
    /// <param name="color">How samples map to colours.</param>
    /// <param name="orientation">How to turn the buffer upright.</param>
    /// <param name="duration">How long the frame is shown; zero when unknown.</param>
    /// <param name="retainer">
    /// How to keep the frame past the call; null when the producer offers nothing, in which case CPU
    /// frames are copied and GPU frames cannot be retained.
    /// </param>
    public VideoFrame(
        VideoStorage storage,
        VideoFormat format,
        MediaTimestamp timestamp,
        ReadOnlySpan<byte> cpuData = default,
        VideoColor color = default,
        VideoOrientation orientation = default,
        TimeSpan duration = default,
        IVideoFrameRetainer? retainer = null
    )
    {
        if (storage.TryGetValue(out CpuImage image))
        {
            if (cpuData.IsEmpty)
            {
                throw new ArgumentException("A CPU frame needs its pixels.", nameof(cpuData));
            }

            PlaneLayout layout = image.Planes;
            _plane0 = Slice(cpuData, format, layout, 0);
            _plane1 = Slice(cpuData, format, layout, 1);
            _plane2 = Slice(cpuData, format, layout, 2);
            _plane3 = Slice(cpuData, format, layout, 3);
            Storage = new CpuImage(Unpacked(layout));
        }
        else
        {
            Storage = storage;
        }

        Format = format;
        Timestamp = timestamp;
        Color = color;
        Orientation = orientation;
        Duration = duration;
        _retainer = retainer;
    }

    private VideoFrame(
        VideoFormat format,
        MediaTimestamp timestamp,
        ReadOnlySpan<byte> plane0,
        int stride0,
        ReadOnlySpan<byte> plane1,
        int stride1,
        ReadOnlySpan<byte> plane2,
        int stride2,
        ReadOnlySpan<byte> plane3,
        int stride3,
        VideoColor color,
        VideoOrientation orientation,
        TimeSpan duration,
        IVideoFrameRetainer? retainer
    )
    {
        int count = PlaneLayout.PlaneCount(format.PixelFormat);
        if (
            plane0.IsEmpty
            || (count > 1 && plane1.IsEmpty)
            || (count > 2 && plane2.IsEmpty)
            || (count > 3 && plane3.IsEmpty)
        )
        {
            throw new ArgumentException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A {format.PixelFormat} frame has {count} planes and needs each of them."
                )
            );
        }

        ReadOnlySpan<VideoPlane> strides =
        [
            new(0, stride0),
            new(0, stride1),
            new(0, stride2),
            new(0, stride3),
        ];
        _plane0 = plane0;
        _plane1 = count > 1 ? plane1 : default;
        _plane2 = count > 2 ? plane2 : default;
        _plane3 = count > 3 ? plane3 : default;
        Storage = new CpuImage(new PlaneLayout(strides[..count]));
        Format = format;
        Timestamp = timestamp;
        Color = color;
        Orientation = orientation;
        Duration = duration;
        _retainer = retainer;
    }

    private VideoFrame(VideoFrame frame, VideoOrientation orientation)
    {
        _plane0 = frame._plane0;
        _plane1 = frame._plane1;
        _plane2 = frame._plane2;
        _plane3 = frame._plane3;
        _retainer = frame._retainer;
        Storage = frame.Storage;
        Format = frame.Format;
        Timestamp = frame.Timestamp;
        Color = frame.Color;
        Orientation = orientation;
        Duration = frame.Duration;
    }

    /// <summary>
    /// Gets where the pixels are. A CPU frame's layout has zero offsets: <see cref="GetPlane"/> returns each
    /// plane from its first row.
    /// </summary>
    public VideoStorage Storage { get; }

    /// <summary>Gets the pixel format and geometry.</summary>
    public VideoFormat Format { get; }

    /// <summary>Gets when the frame was made.</summary>
    public MediaTimestamp Timestamp { get; }

    /// <summary>Gets how samples map to colours.</summary>
    public VideoColor Color { get; }

    /// <summary>Gets how to turn the buffer upright.</summary>
    public VideoOrientation Orientation { get; }

    /// <summary>Gets how long the frame is shown; zero when unknown.</summary>
    public TimeSpan Duration { get; }

    /// <summary>Gets the planes of a CPU frame; zero for a GPU frame.</summary>
    public int PlaneCount => Storage.TryGetValue(out CpuImage image) ? image.Planes.Count : 0;

    /// <summary>
    /// A frame in CPU memory whose planes are separate buffers, as decoders produce them. Pass the planes
    /// the format has (<see cref="PlaneLayout.PlaneCount"/>) and leave the rest empty.
    /// </summary>
    /// <param name="format">The pixel format and geometry.</param>
    /// <param name="timestamp">When the frame was made.</param>
    /// <param name="plane0">The first plane: luma, or the packed pixels.</param>
    /// <param name="stride0">Bytes from one row of <paramref name="plane0"/> to the next.</param>
    /// <param name="plane1">The second plane, if the format has one.</param>
    /// <param name="stride1">Bytes from one row of <paramref name="plane1"/> to the next.</param>
    /// <param name="plane2">The third plane, if the format has one.</param>
    /// <param name="stride2">Bytes from one row of <paramref name="plane2"/> to the next.</param>
    /// <param name="plane3">The fourth plane, alpha, if the format has one.</param>
    /// <param name="stride3">Bytes from one row of <paramref name="plane3"/> to the next.</param>
    /// <param name="color">How samples map to colours.</param>
    /// <param name="orientation">How to turn the buffer upright.</param>
    /// <param name="duration">How long the frame is shown; zero when unknown.</param>
    /// <param name="retainer">How to keep the frame past the call; null to copy it.</param>
    /// <returns>The frame over the planes.</returns>
    public static VideoFrame FromPlanes(
        VideoFormat format,
        MediaTimestamp timestamp,
        ReadOnlySpan<byte> plane0,
        int stride0,
        ReadOnlySpan<byte> plane1 = default,
        int stride1 = 0,
        ReadOnlySpan<byte> plane2 = default,
        int stride2 = 0,
        ReadOnlySpan<byte> plane3 = default,
        int stride3 = 0,
        VideoColor color = default,
        VideoOrientation orientation = default,
        TimeSpan duration = default,
        IVideoFrameRetainer? retainer = null
    ) =>
        new(
            format,
            timestamp,
            plane0,
            stride0,
            plane1,
            stride1,
            plane2,
            stride2,
            plane3,
            stride3,
            color,
            orientation,
            duration,
            retainer
        );

    /// <summary>The same frame, same pixels, with another orientation: no copy.</summary>
    /// <param name="orientation">How to turn the buffer upright.</param>
    /// <returns>The frame.</returns>
    public VideoFrame WithOrientation(VideoOrientation orientation) => new(this, orientation);

    /// <summary>
    /// The left part of a 4:2:0 frame in memory, as a frame of its own over the same pixels: no copy and
    /// no conversion, as each row's left part is a prefix of the row at the same stride. The colour of a
    /// side-by-side frame whose alpha is not wanted. Retaining it copies, as its pixels are the source's.
    /// </summary>
    /// <param name="width">The width kept, even.</param>
    /// <returns>The frame.</returns>
    /// <exception cref="InvalidOperationException">The frame is not NV12 or I420 in memory.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The width is odd, not positive or wider than the frame.</exception>
    public VideoFrame LeftOf(int width)
    {
        CheckKept(width, Format.CodedSize.Width, nameof(width));
        return Narrowed(width, Format.CodedSize.Height);
    }

    /// <summary>
    /// The top part of a 4:2:0 frame in memory, as a frame of its own over the same pixels: no copy and
    /// no conversion, as its rows are the frame's first rows at the same strides. The colour of a stacked
    /// frame whose alpha is not wanted. Retaining it copies, as its pixels are the source's.
    /// </summary>
    /// <param name="height">The height kept, even.</param>
    /// <returns>The frame.</returns>
    /// <exception cref="InvalidOperationException">The frame is not NV12 or I420 in memory.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The height is odd, not positive or taller than the frame.</exception>
    public VideoFrame TopOf(int height)
    {
        CheckKept(height, Format.CodedSize.Height, nameof(height));
        return Narrowed(Format.CodedSize.Width, height);
    }

    /// <summary>A plane of a CPU frame, from its first row; its row pitch is the storage layout's stride.</summary>
    /// <param name="index">Which plane.</param>
    /// <returns>The plane's bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The frame has no such plane.</exception>
    public ReadOnlySpan<byte> GetPlane(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(
            (uint)index,
            (uint)PlaneCount,
            nameof(index)
        );
        return index switch
        {
            0 => _plane0,
            1 => _plane1,
            2 => _plane2,
            _ => _plane3,
        };
    }

    /// <summary>Copies the visible picture of a frame in memory.</summary>
    /// <param name="destination">Where it goes.</param>
    /// <param name="layout">Where each plane goes in it, and at which stride.</param>
    /// <exception cref="InvalidOperationException">The frame is not in memory.</exception>
    public void CopyVisibleTo(Span<byte> destination, in PlaneLayout layout)
    {
        if (!Storage.TryGetValue(out CpuImage image))
        {
            throw new InvalidOperationException($"A {Storage.Kind} frame has no planes in memory.");
        }

        VideoRect visible = Format.VisibleRect;
        var packed = PlaneLayout.Packed(
            Format.PixelFormat,
            new VideoSize(visible.Width, visible.Height)
        );
        for (int plane = 0; plane < packed.Count; plane++)
        {
            (int left, int top) = PlaneLayout.Origin(Format.PixelFormat, plane, visible);
            int stride = image.Planes[plane].Stride;
            int rowBytes = packed[plane].Stride;
            int rows = PlaneLayout.PlaneRows(Format.PixelFormat, plane, visible.Height);
            ReadOnlySpan<byte> from = GetPlane(plane)[((top * stride) + left)..];
            Span<byte> to = destination[layout[plane].Offset..];
            int toStride = layout[plane].Stride;
            if (stride == rowBytes && toStride == rowBytes)
            {
                from[..(rows * rowBytes)].CopyTo(to);
                continue;
            }

            for (int row = 0; row < rows; row++)
            {
                from.Slice(row * stride, rowBytes).CopyTo(to[(row * toStride)..]);
            }
        }
    }

    /// <summary>
    /// Keeps the frame past the call it was passed to. Only the producer knows what that costs: a CPU
    /// pool rents, a GPU source copies into an owned surface or holds its buffer. Without a producer
    /// retainer a CPU frame is copied into pooled memory.
    /// </summary>
    /// <returns>A lease, released exactly once by disposing it.</returns>
    /// <exception cref="NotSupportedException">A GPU frame whose producer cannot keep it.</exception>
    public VideoFrameLease Retain()
    {
        if (_retainer is not null)
        {
            return _retainer.Retain(in this);
        }

        if (Storage.Kind == VideoStorageKind.Cpu)
        {
            return CpuVideoFrameLease.Copy(in this);
        }

        throw new NotSupportedException(
            $"The producer of this {Storage.Kind} frame cannot keep it past the call."
        );
    }

    // A kept width or height of 4:2:0: even, so no chroma sample spans the cut, and within the frame.
    private static void CheckKept(int kept, int whole, string name)
    {
        if (kept <= 0 || kept > whole || kept % 2 != 0)
        {
            throw new ArgumentOutOfRangeException(
                name,
                kept,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"4:2:0 chroma needs an even {name} from 2 to {whole}."
                )
            );
        }
    }

    // A plane of a buffer laid out as layout says: from its offset, its rows at its stride.
    private static ReadOnlySpan<byte> Slice(
        ReadOnlySpan<byte> data,
        VideoFormat format,
        PlaneLayout layout,
        int plane
    )
    {
        if (plane >= layout.Count)
        {
            return default;
        }

        VideoPlane where = layout[plane];
        int rows = PlaneLayout.PlaneRows(format.PixelFormat, plane, format.CodedSize.Height);
        int length = Math.Min(rows * where.Stride, data.Length - where.Offset);
        return data.Slice(where.Offset, length);
    }

    // The same strides with each plane starting its own span.
    private static PlaneLayout Unpacked(PlaneLayout layout)
    {
        Span<VideoPlane> planes = stackalloc VideoPlane[layout.Count];
        for (int i = 0; i < layout.Count; i++)
        {
            planes[i] = new VideoPlane(0, layout[i].Stride);
        }

        return new PlaneLayout(planes);
    }

    // The frame's own planes and strides, its coded size cut to the width and height kept.
    private VideoFrame Narrowed(int width, int height)
    {
        if (
            !Storage.TryGetValue(out CpuImage image)
            || Format.PixelFormat is not (PixelFormat.Nv12 or PixelFormat.I420)
        )
        {
            throw new InvalidOperationException(
                $"Only an NV12 or I420 frame in memory narrows in place; this one is {Format.PixelFormat} {Storage.Kind}."
            );
        }

        VideoRect visible = Format.VisibleRect;
        VideoFormat narrowed = new(
            Format.PixelFormat,
            new VideoSize(width, height),
            visible with
            {
                Width = Math.Max(0, Math.Min(visible.Width, width - visible.X)),
                Height = Math.Max(0, Math.Min(visible.Height, height - visible.Y)),
            }
        );
        PlaneLayout planes = image.Planes;
        return FromPlanes(
            narrowed,
            Timestamp,
            _plane0,
            planes[0].Stride,
            _plane1,
            planes.Count > 1 ? planes[1].Stride : 0,
            _plane2,
            planes.Count > 2 ? planes[2].Stride : 0,
            color: Color,
            orientation: Orientation,
            duration: Duration
        );
    }
}
