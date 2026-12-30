using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.MacOS.Metal;

/// <summary>A frame on a pooled surface, kept by a consumer; the surface returns to its pool on release.</summary>
internal sealed class IOSurfaceFrameLease : VideoFrameLease, IVideoFrameRetainer
{
    private readonly PooledSurface _surface;

    public IOSurfaceFrameLease(in VideoFrame frame, PooledSurface surface)
        : base(
            frame.Storage,
            frame.Format,
            frame.Timestamp,
            frame.Color,
            frame.Orientation,
            frame.Duration
        )
    {
        _surface = surface;
    }

    protected override IVideoFrameRetainer KeepAgain => this;

    public VideoFrameLease Retain(in VideoFrame frame)
    {
        _surface.Hold();
        return new IOSurfaceFrameLease(in frame, _surface);
    }

    protected override void Release() => _surface.Release();
}
