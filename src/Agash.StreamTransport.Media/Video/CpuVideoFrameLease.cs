using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

// A CPU frame copied into memory rented from the shared pool, its planes back to back at their strides.
internal sealed class CpuVideoFrameLease : VideoFrameLease
{
    // Released leases with their buffers, for the next frame copied: a source that cannot lend its
    // frames is copied every frame, so neither the lease nor its megabytes are new each time.
    private static readonly ConcurrentBag<CpuVideoFrameLease> Spare = [];

    private byte[] _buffer;
    private int _length;

    private CpuVideoFrameLease(in VideoFrame frame, PlaneLayout layout, int length)
        : base(
            new CpuImage(layout),
            frame.Format,
            frame.Timestamp,
            frame.Color,
            frame.Orientation,
            frame.Duration
        )
    {
        _buffer = ArrayPool<byte>.Shared.Rent(length);
        Fill(in frame, layout, length);
    }

    public static CpuVideoFrameLease Copy(in VideoFrame frame)
    {
        _ = frame.Storage.TryGetValue(out CpuImage image);
        Span<VideoPlane> planes = stackalloc VideoPlane[frame.PlaneCount];
        int offset = 0;
        for (int i = 0; i < planes.Length; i++)
        {
            planes[i] = new VideoPlane(offset, image.Planes[i].Stride);
            offset += frame.GetPlane(i).Length;
        }

        PlaneLayout layout = new(planes);
        if (!Spare.TryTake(out CpuVideoFrameLease? lease))
        {
            return new CpuVideoFrameLease(in frame, layout, offset);
        }

        lease.Reuse(in frame, new CpuImage(layout));
        if (lease._buffer.Length < offset)
        {
            ArrayPool<byte>.Shared.Return(lease._buffer);
            lease._buffer = ArrayPool<byte>.Shared.Rent(offset);
        }

        lease.Fill(in frame, layout, offset);
        return lease;
    }

    protected override ReadOnlySpan<byte> GetPlane(int index)
    {
        _ = Storage.TryGetValue(out CpuImage image);
        int start = image.Planes[index].Offset;
        int end = index + 1 < image.Planes.Count ? image.Planes[index + 1].Offset : _length;
        return _buffer.AsSpan(start, end - start);
    }

    // The buffer stays with the lease for the next frame copied.
    protected override void Release() => Spare.Add(this);

    private void Fill(in VideoFrame frame, PlaneLayout layout, int length)
    {
        _length = length;
        for (int i = 0; i < frame.PlaneCount; i++)
        {
            frame.GetPlane(i).CopyTo(_buffer.AsSpan(layout[i].Offset));
        }
    }
}
