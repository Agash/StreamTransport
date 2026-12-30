using System.Collections.Concurrent;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>
/// A frame on a pooled texture, kept by a consumer; the texture returns to its pool on release, and the
/// lease to a pool of its own, so keeping a frame allocates nothing once warm.
/// </summary>
internal sealed class D3D12FrameLease : VideoFrameLease, IVideoFrameRetainer
{
    // Released leases, for the next frame kept; any lease holds any texture.
    private static readonly ConcurrentBag<D3D12FrameLease> _spare = [];

    private PooledTexture _texture;

    private D3D12FrameLease(in VideoFrame frame, PooledTexture texture)
        : base(
            frame.Storage,
            frame.Format,
            frame.Timestamp,
            frame.Color,
            frame.Orientation,
            frame.Duration
        )
    {
        _texture = texture;
    }

    protected override IVideoFrameRetainer KeepAgain => this;

    /// <summary>A lease on a frame of the texture, which the caller has already held for it.</summary>
    public static D3D12FrameLease Of(in VideoFrame frame, PooledTexture texture)
    {
        if (!_spare.TryTake(out D3D12FrameLease? lease))
        {
            return new D3D12FrameLease(in frame, texture);
        }

        lease._texture = texture;
        lease.Reuse(in frame);
        return lease;
    }

    public VideoFrameLease Retain(in VideoFrame frame)
    {
        _texture.Hold();
        return Of(in frame, _texture);
    }

    protected override void Release()
    {
        PooledTexture texture = _texture;
        _spare.Add(this);
        texture.Release();
    }
}
