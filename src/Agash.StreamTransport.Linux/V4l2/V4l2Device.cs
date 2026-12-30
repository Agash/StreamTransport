using System.Globalization;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using static Agash.StreamTransport.Linux.Libc;
using static Agash.StreamTransport.Linux.V4l2.V4l2Native;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>An open capture node set to a mode, with its buffers: V4L2's streaming I/O.</summary>
internal sealed class V4l2Device : IDisposable
{
    private const int BufferCount = 6;

    private readonly Lock _gate = new();
    private readonly uint _type;
    private readonly CaptureBuffer[] _buffers;
    private bool _streaming;
    private bool _closed;

    /// <summary>Initializes a new instance of the <see cref="V4l2Device"/> class: opens a node and sets it to a mode.</summary>
    /// <param name="path">The node.</param>
    /// <param name="name">What it is called in errors.</param>
    /// <param name="mode">The mode.</param>
    public V4l2Device(string path, string name, VideoInputMode mode)
    {
        Name = name;
        Fd = Open(path, ORdWr | ONonBlock | OCloExec);
        if (Fd < 0)
        {
            throw new IOException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{path} could not be opened ({Marshal.GetLastPInvokeError()})."
                )
            );
        }

        List<CaptureBuffer> buffers = [];
        try
        {
            Capability capability = default;
            Check(V4l2Native.Control(Fd, QueryCap, ref capability), "query its capabilities");
            _type =
                (capability.Effective & CapVideoCapture) != 0
                    ? BufTypeVideoCapture
                    : BufTypeVideoCaptureMplane;
            Format = SetFormat(mode);
            KeepsOwnRate = mode.FrameRate is { } rate && !SetRate(rate);
            Allocate(buffers);
            _buffers = [.. buffers];
        }
        catch
        {
            foreach (CaptureBuffer buffer in buffers)
            {
                buffer.Close();
            }

            _ = Close(Fd);
            throw;
        }
    }

    /// <summary>Gets what it is called in errors.</summary>
    public string Name { get; }

    /// <summary>Gets its descriptor, which polls as readable when a buffer is filled.</summary>
    public int Fd { get; }

    /// <summary>Gets the format it is set to.</summary>
    public V4l2CaptureFormat Format { get; }

    /// <summary>Gets a value indicating whether it refused the frame rate of the mode.</summary>
    public bool KeepsOwnRate { get; }

    /// <summary>Hands the driver every buffer no frame is on, and starts it.</summary>
    /// <exception cref="IOException">It did not start, or frames kept from before are on every buffer.</exception>
    public void Start()
    {
        lock (_gate)
        {
            int queued = 0;
            foreach (CaptureBuffer buffer in _buffers)
            {
                if (!buffer.InUse)
                {
                    Queue(buffer);
                    queued++;
                }
            }

            if (queued == 0)
            {
                throw new IOException(
                    $"Every buffer of {Name} has a frame on it that is still kept."
                );
            }

            int type = (int)_type;
            Check(V4l2Native.Control(Fd, StreamOn, ref type), "start streaming");
            _streaming = true;
        }
    }

    /// <summary>Stops the driver, which gives up the buffers it has.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _streaming = false;
            int type = (int)_type;
            _ = V4l2Native.Control(Fd, StreamOff, ref type);
        }
    }

    /// <summary>Takes a filled buffer.</summary>
    /// <param name="timestamp">When its picture was captured.</param>
    /// <param name="damaged">Whether the driver says the picture is not whole.</param>
    /// <returns>The buffer, its frame held once; null when none is filled.</returns>
    /// <exception cref="IOException">The device failed, or is gone.</exception>
    public CaptureBuffer? Take(out MediaTimestamp timestamp, out bool damaged)
    {
        Span<Plane> planes = stackalloc Plane[MaxPlanes];
        planes.Clear();
        V4l2Buffer filled = new() { Type = _type, Memory = MemoryMmap };
        if (Control(DqBuf, ref filled, planes) < 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            timestamp = default;
            damaged = false;
            return errno == EAgain
                ? null
                : throw new IOException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{Name} could not hand over a buffer ({errno})."
                    )
                );
        }

        damaged = (filled.Flags & BufFlagError) != 0;
        timestamp =
            (filled.Flags & BufFlagTimestampMask) == BufFlagTimestampMonotonic
                ? MediaTimestamp.Captured(
                    new MediaTime(
                        (filled.TimestampSeconds * 1_000_000_000)
                            + (filled.TimestampMicroseconds * 1000)
                    )
                )
                : MediaTimestamp.Observed(MediaClock.System.Now);
        CaptureBuffer buffer = _buffers[filled.Index];
        buffer.Filled(_type == BufTypeVideoCaptureMplane ? planes : default);
        return buffer;
    }

    /// <summary>
    /// Lets go of the frame on a buffer once; the last to do so hands the buffer back to the driver, unless that has
    /// stopped since.
    /// </summary>
    /// <param name="buffer">The buffer.</param>
    public void Release(CaptureBuffer buffer)
    {
        // Under the lock, so that a start meanwhile either leaves the buffer to this or queues it itself.
        lock (_gate)
        {
            if (!buffer.Drop())
            {
                return;
            }

            if (_streaming)
            {
                Queue(buffer);
            }
        }

        buffer.Close();
    }

    /// <summary>A memory plane of a buffer as a DMA-BUF.</summary>
    /// <param name="index">The buffer.</param>
    /// <param name="plane">The memory plane.</param>
    /// <returns>A descriptor of the caller's, or -1 where the driver exports none.</returns>
    public int Export(uint index, int plane)
    {
        ExportBuffer export = new()
        {
            Type = _type,
            Index = index,
            Plane = (uint)plane,
            Flags = OCloExec,
        };
        return V4l2Native.Control(Fd, ExpBuf, ref export) == 0 ? export.Fd : -1;
    }

    /// <summary>Closes the node. Buffers with frames on them stay mapped until those are let go of.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _streaming = false;
        }

        foreach (CaptureBuffer buffer in _buffers)
        {
            buffer.Close();
        }

        _ = Close(Fd);
    }

    // The mode in the first of its V4L2 formats the driver takes; a driver may choose another size.
    private V4l2CaptureFormat SetFormat(VideoInputMode mode)
    {
        foreach (uint fourcc in V4l2Formats.FromMedia(mode.PixelFormat))
        {
            Format request = V4l2CaptureFormat.Request(_type, mode, fourcc);
            if (V4l2Native.Control(Fd, SetFmt, ref request) < 0)
            {
                continue;
            }

            var format = V4l2CaptureFormat.Of(request, mode.PixelFormat);
            if (format.FourCc == fourcc)
            {
                return format;
            }
        }

        throw new NotSupportedException($"{Name} did not take {mode}.");
    }

    // Whether the driver took the frame interval; one that cannot change it keeps its own.
    private bool SetRate(double rate)
    {
        StreamParm parm = new()
        {
            Type = _type,
            TimePerFrameNumerator = 1000,
            TimePerFrameDenominator = (uint)Math.Round(rate * 1000, MidpointRounding.ToEven),
        };
        return V4l2Native.Control(Fd, SetParm, ref parm) == 0;
    }

    private void Allocate(List<CaptureBuffer> buffers)
    {
        RequestBuffers request = new()
        {
            Count = BufferCount,
            Type = _type,
            Memory = MemoryMmap,
        };
        Check(V4l2Native.Control(Fd, ReqBufs, ref request), "allocate buffers");
        if (request.Count == 0)
        {
            throw new IOException($"{Name} allocated no buffers.");
        }

        Span<Plane> planes = stackalloc Plane[MaxPlanes];
        Span<CaptureBuffer.Mapping> mappings =
            stackalloc CaptureBuffer.Mapping[Format.MemoryPlanes];
        for (uint index = 0; index < request.Count; index++)
        {
            planes.Clear();
            V4l2Buffer described = new()
            {
                Index = index,
                Type = _type,
                Memory = MemoryMmap,
            };
            Check(Control(QueryBuf, ref described, planes), "describe a buffer");
            for (int i = 0; i < mappings.Length; i++)
            {
                mappings[i] =
                    _type == BufTypeVideoCaptureMplane
                        ? new CaptureBuffer.Mapping(planes[i].MemOffset, planes[i].Length)
                        : new CaptureBuffer.Mapping(described.Offset, described.Length);
            }

            buffers.Add(new CaptureBuffer(this, index, mappings));
        }
    }

    // Called holding the lock.
    private void Queue(CaptureBuffer buffer)
    {
        Span<Plane> planes = stackalloc Plane[MaxPlanes];
        planes.Clear();
        V4l2Buffer request = new()
        {
            Index = buffer.Index,
            Type = _type,
            Memory = MemoryMmap,
        };

        // A device that is gone refuses it, and says so to the thread that takes buffers.
        _ = Control(QBuf, ref request, planes);
    }

    // A request about a buffer, which for a multi-planar node points at the array of its memory planes.
    private int Control(nuint request, ref V4l2Buffer buffer, Span<Plane> planes)
    {
        if (_type != BufTypeVideoCaptureMplane)
        {
            return V4l2Native.Control(Fd, request, ref buffer);
        }

        fixed (Plane* pointer = planes)
        {
            buffer.Planes = pointer;
            buffer.Length = (uint)planes.Length;
            int result = V4l2Native.Control(Fd, request, ref buffer);
            buffer.Planes = null;
            return result;
        }
    }

    private void Check(int result, string what)
    {
        if (result < 0)
        {
            throw new IOException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{Name} could not {what} ({Marshal.GetLastPInvokeError()})."
                )
            );
        }
    }
}
