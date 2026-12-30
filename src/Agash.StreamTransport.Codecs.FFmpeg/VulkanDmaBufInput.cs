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

// A DMA-BUF handed to a Vulkan Video encoder in place: its memory is imported as an image made for the
// encoder's input, taken from its producer while the encoder reads it and given back once the encoder
// has. Producers cycle a few buffers, so each buffer's import is kept while it keeps coming back. A buffer
// whose layout this GPU cannot encode from is imported the same way as an image for reads, and copied on
// the GPU into a surface of the encoder's pool: the copy waits for the producer, the encoder waits for the
// copy, and the buffer goes back after both, all on the GPU.
[SupportedOSPlatform("linux")]
internal sealed class VulkanDmaBufInput : EncoderInput
{
    // Imports kept for buffers not in use: a decoder cycles its whole surface pool, references included.
    private const int KeptImports = 32;

    private readonly FF.HardwareDevice _device;
    private readonly FF.HardwareFramePool _pool;
    private readonly FF.VulkanDmaBufImporter _importer;
    private readonly VideoSize _size;
    private readonly Dictionary<ImportKey, Import> _imports = [];
    private readonly Queue<(long Pts, Import Import)> _reading = new();
    private readonly Action<ulong> _copying;
    private readonly Func<ulong, bool> _readsInPlace;
    private readonly Dictionary<ulong, bool> _inPlace = [];
    private FF.HardwareFramePool? _reads;
    private FF.VulkanDmaBufImporter? _readImporter;
    private FF.VulkanFrameCopier? _copier;
    private long _uses;

    // Takes ownership of the device; copying is told once for each modifier the GPU cannot read in place.
    // readsInPlace overrides the GPU's answer, for exercising the copy on a GPU that never needs it.
    public VulkanDmaBufInput(
        FF.HardwareDevice device,
        PixelFormat format,
        VideoSize size,
        Action<ulong> copying,
        Func<ulong, bool>? readsInPlace = null
    )
    {
        _device = device;
        _size = size;
        _copying = copying;
        _pool = FF.HardwareFramePool.Create(
            device,
            FF.PixelFormat.Vulkan,
            Formats.ToFFmpeg(format),
            size.Width,
            size.Height
        );
        _importer = new FF.VulkanDmaBufImporter(_pool);
        _readsInPlace = readsInPlace ?? _importer.Supports;
    }

    public override FF.PixelFormat ContextFormat => FF.PixelFormat.Vulkan;

    public override FF.HardwareFramePool Pool => _pool;

    public override void Prepare(in VideoFrame frame, long pts, FF.Frame destination)
    {
        DmaBufImage image = DmaBufs.Picture(in frame);
        var key = ImportKey.Of(in image);
        if (!key.InOneBuffer)
        {
            throw new NotSupportedException(
                "A picture in several DMA-BUFs cannot be encoded: Vulkan reads a picture from one buffer."
            );
        }

        if (!_inPlace.TryGetValue(image.Modifier, out bool inPlace))
        {
            inPlace = _readsInPlace(image.Modifier);
            _inPlace.Add(image.Modifier, inPlace);
            if (!inPlace)
            {
                _copying(image.Modifier);
            }
        }

        // The modifier is part of the key, so a buffer is always imported by the same importer. Its
        // descriptor is made only for a buffer not seen before.
        if (!_imports.TryGetValue(key, out Import? import))
        {
            Evict();
            import = new Import(inPlace ? _importer : ReadImporter());
            import.Importer.Import(
                DmaBufs.ToDrmPrime(image),
                _size.Width,
                _size.Height,
                import.Frame
            );
            _imports.Add(key, import);
        }

        if (import.Reading++ == 0)
        {
            // The encoder's GPU work waits for the producer's sync point; a device that cannot import
            // one waits for it here.
            FF.DrmSyncPoint? ready = null;
            if (image.Sync is { } sync)
            {
                if (import.Importer.WaitsForSyncPoints)
                {
                    ready = new FF.DrmSyncPoint(sync.AcquireSyncobj, sync.AcquirePoint);
                }
                else
                {
                    DmaBufs.WaitUntilWritten(in image);
                }
            }

            import.Importer.Acquire(import.Frame, ready);
        }

        import.LastUse = ++_uses;
        _reading.Enqueue((pts, import));
        if (inPlace)
        {
            destination.Reference(import.Frame);
        }
        else
        {
            _pool.RentTo(destination);
            _copier ??= new FF.VulkanFrameCopier(_device);
            _ = _copier.Copy(import.Frame, destination);
        }
    }

    public override void Read(long pts)
    {
        while (_reading.TryPeek(out (long Pts, Import Import) oldest) && oldest.Pts <= pts)
        {
            _ = _reading.Dequeue();
            if (--oldest.Import.Reading == 0)
            {
                oldest.Import.Importer.Release(oldest.Import.Frame);
            }
        }
    }

    public override void Dispose()
    {
        // The encoder is closed: whatever it was still reading goes back to its producer.
        Read(long.MaxValue);
        foreach (Import import in _imports.Values)
        {
            import.Frame.Dispose();
        }

        _imports.Clear();
        _copier?.Dispose();
        _importer.Dispose();
        _readImporter?.Dispose();
        _reads?.Dispose();
        _pool.Dispose();
        _device.Dispose();
    }

    // Imports for buffers the encoder cannot read in place: images made for copying from, which take
    // layouts an encoder's input does not.
    private FF.VulkanDmaBufImporter ReadImporter()
    {
        if (_readImporter is { } importer)
        {
            return importer;
        }

        _reads = FF.HardwareFramePool.Create(
            _device,
            FF.PixelFormat.Vulkan,
            _pool.SoftwareFormat,
            _size.Width,
            _size.Height,
            configure: static pool =>
            {
                // SAFETY: a Vulkan pool's context is of this type.
                unsafe
                {
                    ((AVVulkanFramesContext*)pool.Context->hwctx)->usage =
                        VkImageUsageFlagBits.VK_IMAGE_USAGE_TRANSFER_SRC_BIT
                        | VkImageUsageFlagBits.VK_IMAGE_USAGE_SAMPLED_BIT;
                }
            }
        );
        _readImporter = new FF.VulkanDmaBufImporter(_reads);
        return _readImporter;
    }

    // Drops the least recently used import no frame is reading, once the producer has shown more buffers
    // than a pool holds.
    private void Evict()
    {
        if (_imports.Count < KeptImports)
        {
            return;
        }

        KeyValuePair<ImportKey, Import>? oldest = null;
        foreach (KeyValuePair<ImportKey, Import> entry in _imports)
        {
            if (
                entry.Value.Reading == 0
                && (oldest is null || entry.Value.LastUse < oldest.Value.Value.LastUse)
            )
            {
                oldest = entry;
            }
        }

        if (oldest is { } evicted)
        {
            _ = _imports.Remove(evicted.Key);
            evicted.Value.Frame.Dispose();
        }
    }

    private sealed class Import(FF.VulkanDmaBufImporter importer)
    {
        public FF.VulkanDmaBufImporter Importer { get; } = importer;

        public FF.Frame Frame { get; } = new();

        // Frames sent to the encoder from this buffer that it has not finished reading.
        public int Reading { get; set; }

        public long LastUse { get; set; }
    }
}
