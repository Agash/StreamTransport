using CoreVideo;

namespace Agash.StreamTransport.MacOS.Metal;

/// <summary>
/// A pooled IOSurface, counted: the processor holds it while it delivers the surface, and each kept
/// frame holds it again. It returns to the pool when the last holder releases it.
/// </summary>
internal sealed class PooledSurface(CVPixelBuffer buffer, IOSurface.IOSurface surface)
{
    private int _holds = 1;

    public IOSurface.IOSurface Surface { get; } = surface;

    public nint Handle => Surface.Handle;

    public void Hold() => Interlocked.Increment(ref _holds);

    public void Release()
    {
        if (Interlocked.Decrement(ref _holds) == 0)
        {
            Surface.Dispose();
            buffer.Dispose();
        }
    }
}
