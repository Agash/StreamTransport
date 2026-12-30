using System.Collections.Immutable;
using System.Runtime.Versioning;
using Agash.StreamTransport.Media;
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.D3D11VAExtensions;
using static FFmpeg.Interop.D3D12VAExtensions;
using static FFmpeg.Interop.DrmExtensions;
using static FFmpeg.Interop.HardwareFrameExtensions;
using static FFmpeg.Interop.VideoToolboxExtensions;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

// A DMA-BUF imported as DRM PRIME and mapped into the encoder's VA-API surfaces, which take the
// buffer's memory as it is.
[SupportedOSPlatform("linux")]
internal sealed class DmaBufInput : EncoderInput
{
    // Surfaces kept for buffers: a decoder cycles its whole surface pool, references included.
    private const int KeptSurfaces = 32;
    private readonly FF.HardwareDevice _device;

    private readonly FF.HardwareFramePool _pool;
    private readonly VideoSize _size;
    private readonly Dictionary<ImportKey, Surface> _surfaces = [];
    private long _uses;

    // Takes ownership of the device.
    public DmaBufInput(FF.HardwareDevice device, PixelFormat format, VideoSize size)
    {
        _device = device;
        _size = size;
        _pool = FF.HardwareFramePool.Create(
            device,
            device.SurfaceFormat,
            Formats.ToFFmpeg(format),
            size.Width,
            size.Height
        );
    }

    public override FF.PixelFormat ContextFormat => _pool.Format;

    public override FF.HardwareFramePool Pool => _pool;

    // VA-API takes buffers as they are, so a picture still being written is waited for in the kernel.
    // Each buffer is mapped to a surface once and kept while its producer keeps sending it; the encoder
    // takes its own reference to a surface it reads, so dropping one from here never frees it under it.
    public override void Prepare(in VideoFrame frame, long pts, FF.Frame destination)
    {
        DmaBufImage image = DmaBufs.Picture(in frame);
        DmaBufs.WaitUntilWritten(in image);
        var key = ImportKey.Of(in image);
        if (!_surfaces.TryGetValue(key, out Surface? surface))
        {
            Evict();
            surface = new Surface();
            using var imported = FF.Frame.FromDrmPrime(
                DmaBufs.ToDrmPrime(image),
                _size.Width,
                _size.Height
            );
            imported.MapTo(_pool, surface.Frame, FF.HardwareMapAccess.Read);
            _surfaces.Add(key, surface);
        }

        surface.LastUse = ++_uses;
        destination.Reference(surface.Frame);
    }

    public override void Dispose()
    {
        foreach (Surface surface in _surfaces.Values)
        {
            surface.Frame.Dispose();
        }

        _surfaces.Clear();
        _pool.Dispose();
        _device.Dispose();
    }

    // Drops the least recently used surface once the producer has shown more buffers than a pool holds.
    private void Evict()
    {
        if (_surfaces.Count < KeptSurfaces)
        {
            return;
        }

        KeyValuePair<ImportKey, Surface>? oldest = null;
        foreach (KeyValuePair<ImportKey, Surface> entry in _surfaces)
        {
            if (oldest is null || entry.Value.LastUse < oldest.Value.Value.LastUse)
            {
                oldest = entry;
            }
        }

        if (oldest is { } evicted)
        {
            _ = _surfaces.Remove(evicted.Key);
            evicted.Value.Frame.Dispose();
        }
    }

    private sealed class Surface
    {
        public FF.Frame Frame { get; } = new();

        public long LastUse { get; set; }
    }
}
