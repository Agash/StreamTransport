using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.MacOS.Metal;

/// <summary>Brings one stream's pictures in memory onto surfaces, which the GPU shares with the CPU.</summary>
internal sealed class MetalUploads : IDisposable
{
    private IOSurfacePool? _pool;

    /// <summary>Copies the visible picture of a frame onto a surface.</summary>
    /// <param name="frame">A frame in memory.</param>
    /// <returns>The surface, held once.</returns>
    public PooledSurface Upload(in VideoFrame frame)
    {
        VideoRect visible = frame.Format.VisibleRect;
        VideoSize size = new(visible.Width, visible.Height);
        PixelFormat format = frame.Format.PixelFormat;
        if (_pool?.Makes(format, size, frame.Color.Range) != true)
        {
            _pool?.Dispose();
            _pool = new IOSurfacePool(format, size, frame.Color.Range);
        }

        PooledSurface surface = _pool.Rent();
        try
        {
            using SurfaceMemory memory = new(surface.Surface, format, write: true);
            frame.CopyVisibleTo(memory.Bytes, memory.Layout);
            return surface;
        }
        catch
        {
            surface.Release();
            throw;
        }
    }

    /// <summary>Frees the surfaces nothing holds, and the rest once they are let go of.</summary>
    public void Dispose() => _pool?.Dispose();
}
