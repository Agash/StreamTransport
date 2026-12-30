using Agash.StreamTransport.Media;
using CoreVideo;

namespace Agash.StreamTransport.MacOS.Metal;

/// <summary>
/// IOSurfaces of one format and size from a Core Video pixel-buffer pool, which lays out planes as
/// VideoToolbox and Metal expect and recycles surfaces once nothing holds them.
/// </summary>
internal sealed class IOSurfacePool : IDisposable
{
    private readonly CVPixelBufferPool _pool;

    public IOSurfacePool(PixelFormat format, VideoSize size, ColorRange range = ColorRange.Limited)
    {
        Format = format;
        Size = size;
        Range = range;
        CVPixelBufferPoolSettings settings = new() { MinimumBufferCount = 3 };
        CVPixelBufferAttributes attributes = new()
        {
            PixelFormatType = PixelFormatType(format, range),
            Width = size.Width,
            Height = size.Height,
            AllocateWithIOSurface = true,
            MetalCompatibility = true,
        };
        _pool = new CVPixelBufferPool(settings, attributes);
    }

    public PixelFormat Format { get; }

    public VideoSize Size { get; }

    /// <summary>The range the surfaces say their Y'CbCr is in, which VideoToolbox reads them by.</summary>
    public ColorRange Range { get; }

    /// <summary>A surface, held once; release it when done.</summary>
    /// <returns>The surface.</returns>
    public PooledSurface Rent()
    {
        CVPixelBuffer buffer = _pool.CreatePixelBuffer()
            ?? throw new InvalidOperationException("The pixel-buffer pool gave no buffer.");
        IOSurface.IOSurface surface = buffer.GetIOSurface()
            ?? throw new InvalidOperationException("The pixel buffer has no IOSurface.");
        return new PooledSurface(buffer, surface);
    }

    public void Dispose() => _pool.Dispose();

    /// <summary>Whether this pool makes surfaces of a format, size and range.</summary>
    /// <param name="format">The format.</param>
    /// <param name="size">The size.</param>
    /// <param name="range">The range.</param>
    /// <returns>Whether it does.</returns>
    public bool Makes(PixelFormat format, VideoSize size, ColorRange range = ColorRange.Limited) =>
        Format == format
        && Size == size
        && (Range == ColorRange.Full) == (range == ColorRange.Full);

    private static CVPixelFormatType PixelFormatType(PixelFormat format, ColorRange range) =>
        format switch
        {
            PixelFormat.Nv12 when range == ColorRange.Full =>
                CVPixelFormatType.CV420YpCbCr8BiPlanarFullRange,
            PixelFormat.Nv12 => CVPixelFormatType.CV420YpCbCr8BiPlanarVideoRange,
            PixelFormat.Bgra => CVPixelFormatType.CV32BGRA,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
        };
}
