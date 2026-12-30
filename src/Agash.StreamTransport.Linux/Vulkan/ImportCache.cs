using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// Imports of producers' DMA-BUF pictures, kept across frames. Producers hand over the same few buffers in turn, so
/// a buffer is imported once and reused while it keeps coming back. A buffer is known by its inode, which stays its
/// own while an import holds it, with the planes' places and how it is read. Imports not used for a while are
/// dropped, so a stream that renegotiates does not keep its old buffers alive.
/// </summary>
/// <param name="engine">The GPU.</param>
internal sealed class ImportCache(VulkanEngine engine)
{
    // Uses after which an import nobody holds is dropped: several turns of any producer's pool.
    private const long Idle = 64;

    private readonly Dictionary<Key, Entry> _entries = [];

    // The keys DropIdle removes, kept between calls so a lookup allocates nothing; under the gate.
    private readonly List<Key> _idle = [];
    private readonly Lock _gate = new();
    private long _uses;

    /// <summary>Gets how many imports are kept.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// A producer's picture as an image of this device, held until the lease is disposed or its batch has run.
    /// </summary>
    /// <param name="picture">
    /// The picture. An NV12 picture described by one plane is contiguous, its chroma following the luma at the same
    /// stride.
    /// </param>
    /// <param name="format">How its texels are read or written.</param>
    /// <param name="codedSize">The size of the whole image, beyond the part that is visible.</param>
    /// <param name="usage">What the image is used for.</param>
    /// <returns>The import.</returns>
    public Lease Import(
        in DmaBufImage picture,
        PixelFormat format,
        VideoSize codedSize,
        VkImageUsageFlags usage
    )
    {
        DmaBufPlane luma = picture[0];
        DmaBufPlane? chroma;
        if (format != PixelFormat.Nv12)
        {
            chroma = null;
        }
        else
        {
            chroma =
                picture.PlaneCount > 1
                    ? picture[1]
                    : luma with
                    {
                        Offset = luma.Offset + (luma.Stride * codedSize.Height),
                    };
        }

        Key key = new(
            Place.Of(luma),
            chroma is { } plane ? Place.Of(plane) : default,
            picture.Modifier,
            format,
            codedSize,
            usage
        );
        lock (_gate)
        {
            _uses++;
            if (!_entries.TryGetValue(key, out Entry? entry))
            {
                DmaBufImage whole = new(
                    chroma is { } second ? [luma, second] : [luma],
                    picture.DrmFormat,
                    picture.Modifier,
                    picture.Device
                );
                entry = new Entry(
                    VulkanPictures.Import(
                        engine,
                        in whole,
                        PicturePlane.Of(format, codedSize),
                        usage
                    )
                );
                _entries[key] = entry;
            }

            entry.Holds++;
            entry.LastUse = _uses;
            DropIdle();
            return new Lease(this, entry);
        }
    }

    /// <summary>Lets go of an import.</summary>
    /// <param name="entry">What the lease held.</param>
    public void Release(Entry entry)
    {
        lock (_gate)
        {
            entry.Holds--;
        }
    }

    // Called holding the gate.
    private void DropIdle()
    {
        foreach ((Key key, Entry entry) in _entries)
        {
            if (entry.Holds == 0 && _uses - entry.LastUse > Idle)
            {
                _idle.Add(key);
            }
        }

        foreach (Key key in _idle)
        {
            _ = _entries.Remove(key, out Entry? entry);
            // ! The key was taken from the entries under the same lock.
            foreach (VulkanImage image in entry!.Images)
            {
                image.Dispose();
            }
        }

        _idle.Clear();
    }

    /// <summary>A kept import.</summary>
    /// <param name="images">Its planes.</param>
    internal sealed class Entry(VulkanImage[] images)
    {
        /// <summary>Gets its planes.</summary>
        public VulkanImage[] Images { get; } = images;

        /// <summary>Gets or sets how many hold it.</summary>
        public int Holds { get; set; }

        /// <summary>Gets or sets when it was last asked for, in uses of the cache.</summary>
        public long LastUse { get; set; }
    }

    /// <summary>A held import.</summary>
    /// <param name="Cache">Where it is kept.</param>
    /// <param name="Entry">What is held.</param>
    internal readonly record struct Lease(ImportCache Cache, Entry Entry) : IDisposable
    {
        /// <summary>Gets the picture's planes.</summary>
        public VulkanImage[] Planes => Entry.Images;

        /// <inheritdoc/>
        public void Dispose() => Cache.Release(Entry);
    }

    // Where a plane lies: its DMA-BUF, by device and inode, and the place in it.
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Place((ulong Device, ulong Inode) Buffer, int Offset, int Stride)
    {
        public static Place Of(DmaBufPlane plane) =>
            new(DmaBufIdentity.Of(plane.Fd), plane.Offset, plane.Stride);
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Key(
        Place Luma,
        Place Chroma,
        ulong Modifier,
        PixelFormat Format,
        VideoSize CodedSize,
        VkImageUsageFlags Usage
    );
}
