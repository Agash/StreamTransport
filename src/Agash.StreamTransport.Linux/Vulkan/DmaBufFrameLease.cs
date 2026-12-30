using System.Collections.Concurrent;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// A frame on a pooled picture, kept by a consumer; the picture returns to its pool on release, and the
/// lease to a pool of its own, so keeping a frame allocates nothing once warm.
/// </summary>
internal sealed class DmaBufFrameLease : VideoFrameLease, IVideoFrameRetainer
{
    // Released leases, for the next frame kept; any lease holds any picture.
    private static readonly ConcurrentBag<DmaBufFrameLease> _spare = [];

    private PooledDmaBuf _picture;

    private DmaBufFrameLease(in VideoFrame frame, PooledDmaBuf picture)
        : base(
            frame.Storage,
            frame.Format,
            frame.Timestamp,
            frame.Color,
            frame.Orientation,
            frame.Duration
        )
    {
        _picture = picture;
    }

    protected override IVideoFrameRetainer KeepAgain => this;

    /// <summary>A lease on a frame of the picture, which the caller has already held for it.</summary>
    public static DmaBufFrameLease Of(in VideoFrame frame, PooledDmaBuf picture)
    {
        if (!_spare.TryTake(out DmaBufFrameLease? lease))
        {
            return new DmaBufFrameLease(in frame, picture);
        }

        lease._picture = picture;
        lease.Reuse(in frame);
        return lease;
    }

    public VideoFrameLease Retain(in VideoFrame frame)
    {
        _picture.Hold();
        return Of(in frame, _picture);
    }

    protected override void Release()
    {
        PooledDmaBuf picture = _picture;
        _spare.Add(this);
        picture.Release();
    }
}
