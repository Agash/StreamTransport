using System.Globalization;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using static Agash.StreamTransport.Linux.Libc;
using static Agash.StreamTransport.Linux.V4l2.V4l2Native;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>
/// One of a driver's buffers: its memory planes mapped and exported as DMA-BUFs, and how many hold it. The device
/// holds it for as long as it is open, so it is unmapped once the device is closed and the last frame on it is let
/// go of.
/// </summary>
internal sealed class CaptureBuffer
{
    private readonly V4l2Device _device;
    private readonly MemoryPlane[] _memory;
    private int _frames;
    private int _holds = 1;

    /// <summary>Initializes a new instance of the <see cref="CaptureBuffer"/> class: maps and exports a buffer.</summary>
    /// <param name="device">The device.</param>
    /// <param name="index">Which buffer.</param>
    /// <param name="planes">Its memory planes, as the driver describes them.</param>
    public CaptureBuffer(V4l2Device device, uint index, ReadOnlySpan<Mapping> planes)
    {
        _device = device;
        Index = index;
        _memory = new MemoryPlane[planes.Length];
        Array.Fill(_memory, MemoryPlane.None);
        try
        {
            for (int i = 0; i < _memory.Length; i++)
            {
                // SAFETY: the address is the kernel's to choose.
                nint map =
                    unsafe(
                    Mmap(0, planes[i].Length, ProtRead, MapShared, device.Fd, planes[i].Offset)
                );
                if (map == -1)
                {
                    throw new IOException(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Buffer {index} of {device.Name} could not be mapped ({Marshal.GetLastPInvokeError()})."
                        )
                    );
                }

                _memory[i] = new MemoryPlane(map, planes[i].Length, device.Export(index, i), 0);
            }
        }
        catch
        {
            Unmap();
            throw;
        }
    }

    /// <summary>Gets which of the driver's buffers it is.</summary>
    public uint Index { get; }

    /// <summary>Gets a value indicating whether a frame is on it, so the driver must not have it.</summary>
    public bool InUse => Volatile.Read(ref _frames) != 0;

    /// <summary>Gets a value indicating whether a GPU can import the frame on it.</summary>
    public bool Imports =>
        _device.Format.Imports
        && _memory.All(static m =>
            m.Exported >= 0 && m.DataStart % V4l2CaptureFormat.ImportAlignment == 0
        );

    /// <summary>Takes a buffer the driver filled, held once.</summary>
    /// <param name="planes">What the driver says of its memory planes; empty for a single-planar node.</param>
    public void Filled(ReadOnlySpan<Plane> planes)
    {
        for (int i = 0; i < planes.Length && i < _memory.Length; i++)
        {
            _memory[i] = _memory[i] with { DataStart = (int)planes[i].DataOffset };
        }

        _ = Interlocked.Increment(ref _holds);
        Volatile.Write(ref _frames, 1);
    }

    /// <summary>Holds the frame on it once more.</summary>
    public void Hold() => Interlocked.Increment(ref _frames);

    /// <summary>Lets go of the frame on it; the last to do so hands it back to the driver.</summary>
    public void Release() => _device.Release(this);

    /// <summary>Counts one holder of the frame less.</summary>
    /// <returns>Whether it was the last.</returns>
    public bool Drop() => Interlocked.Decrement(ref _frames) == 0;

    /// <summary>Lets go of the buffer itself: the device when it closes, and each frame that was on it.</summary>
    public void Close()
    {
        if (Interlocked.Decrement(ref _holds) == 0)
        {
            Unmap();
        }
    }

    /// <summary>A plane of the picture on it.</summary>
    /// <param name="index">Which.</param>
    /// <returns>Its bytes, while the frame is held.</returns>
    public ReadOnlySpan<byte> GetPlane(int index)
    {
        CapturePlane plane = _device.Format.Planes[index];
        MemoryPlane memory = _memory[plane.Memory];
        VideoFormat picture = _device.Format.Picture;
        int rows = PlaneLayout.PlaneRows(picture.PixelFormat, index, picture.CodedSize.Height);
        int start = memory.DataStart + plane.Offset;
        int length = Math.Min(rows * plane.Stride, (int)memory.Length - start);

        // SAFETY: the plane is inside the mapping, which lasts while the frame on the buffer is held.
        return unsafe(new ReadOnlySpan<byte>((byte*)memory.Address + start, length));
    }

    /// <summary>The picture on it as a DMA-BUF.</summary>
    /// <param name="device">The GPU of the consumer it is for.</param>
    /// <returns>The storage.</returns>
    public DmaBufImage Share(GpuIdentity device)
    {
        V4l2CaptureFormat format = _device.Format;
        Span<DmaBufPlane> planes = stackalloc DmaBufPlane[format.Planes.Length];
        for (int i = 0; i < planes.Length; i++)
        {
            CapturePlane plane = format.Planes[i];
            MemoryPlane memory = _memory[plane.Memory];
            planes[i] = new DmaBufPlane(
                memory.Exported,
                memory.DataStart + plane.Offset,
                plane.Stride
            );
        }

        return new DmaBufImage(
            planes,
            V4l2Formats.DrmFourCc(format.Picture.PixelFormat),
            0,
            device
        );
    }

    private void Unmap()
    {
        foreach (MemoryPlane memory in _memory)
        {
            if (memory.Exported >= 0)
            {
                _ = Libc.Close(memory.Exported);
            }

            if (memory.Address != -1)
            {
                // SAFETY: the mapping is this buffer's, and no frame is on it.
                _ = unsafe(Munmap(memory.Address, memory.Length));
            }
        }

        Array.Fill(_memory, MemoryPlane.None);
    }

    /// <summary>A memory plane to map.</summary>
    /// <param name="Offset">Where the driver offers it.</param>
    /// <param name="Length">Its length.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Mapping(long Offset, nuint Length);

    // A memory plane: its mapping, its DMA-BUF (-1 when the driver exports none), and where the picture starts.
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct MemoryPlane(
        nint Address,
        nuint Length,
        int Exported,
        int DataStart
    )
    {
        public static MemoryPlane None { get; } = new(-1, 0, -1, 0);
    }
}
