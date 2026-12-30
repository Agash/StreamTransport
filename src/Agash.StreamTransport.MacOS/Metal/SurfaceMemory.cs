using Agash.StreamTransport.Media;
using IOSurface;

namespace Agash.StreamTransport.MacOS.Metal;

/// <summary>A surface locked for the CPU, until this is disposed.</summary>
internal readonly ref struct SurfaceMemory : IDisposable
{
    private readonly IOSurface.IOSurface _surface;
    private readonly IOSurfaceLockOptions _options;

    /// <summary>Locks a surface, which waits for the GPU to be done with it.</summary>
    /// <param name="surface">The surface.</param>
    /// <param name="format">Its pixel format: BGRA or NV12.</param>
    /// <param name="write">Whether it is written.</param>
    public SurfaceMemory(IOSurface.IOSurface surface, PixelFormat format, bool write = false)
    {
        _surface = surface;
        _options = write ? default : IOSurfaceLockOptions.ReadOnly;
        int result = surface.Lock(_options);
        if (result != 0)
        {
            throw new InvalidOperationException($"The surface could not be locked ({result}).");
        }

        nint start = surface.BaseAddress;
        Layout =
            format == PixelFormat.Nv12
                ? new PlaneLayout([PlaneAt(surface, 0, start), PlaneAt(surface, 1, start)])
                : new PlaneLayout([new VideoPlane(0, (int)surface.BytesPerRow)]);

        // SAFETY: the memory is the surface's own, mapped until it is unlocked.
        Bytes = unsafe(new Span<byte>((void*)start, (int)surface.AllocationSize));
    }

    /// <summary>The surface's memory.</summary>
    public Span<byte> Bytes { get; }

    /// <summary>Where its planes are in it.</summary>
    public PlaneLayout Layout { get; }

    /// <summary>Unlocks it.</summary>
    public void Dispose() => _ = _surface.Unlock(_options);

    private static VideoPlane PlaneAt(IOSurface.IOSurface surface, nuint plane, nint start) =>
        new((int)(surface.GetBaseAddress(plane) - start), (int)surface.GetBytesPerRow(plane));
}
