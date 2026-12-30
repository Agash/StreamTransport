using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Linux.Vulkan;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PipeWire.NET;
using PipeWire.NET.Media;
using PipeWirePlane = PipeWire.NET.Media.VideoPlane;
using PixelFormat = Agash.StreamTransport.Media.PixelFormat;
using VideoFrame = Agash.StreamTransport.Media.VideoFrame;

namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>
/// Publishes frames as a PipeWire video node, which OBS and every other PipeWire consumer sees as a
/// camera. Frames are pushed as they arrive into a free buffer of the node, with at most one waiting
/// for the consumer: a frame offered while the last has not been taken is skipped. GPU frames stay on
/// the GPU: DMA-BUF frames (BGRA, RGBA or NV12) go into buffers shared with the consumer, drawn there by
/// a processor (<see cref="Render{TState}"/>) or copied there once on the GPU; a consumer that cannot
/// import a shared buffer gets them read back into memory. Frames in memory (BGRA, RGBA, NV12 or I420)
/// are written once into the daemon's buffer.
/// <para>
/// The node enumerates every format the sink delivers, as a camera does, the first frame's first: shared
/// buffers in BGRA, RGBA and NV12, memory in those and I420. The consumer picks one, and
/// <see cref="Constraints"/> then names that format alone, so the session converts frames into it. The
/// node takes the size, colour and storage of the first frame, declares the colour so consumers convert
/// it correctly, and is made again when any of them change.
/// </para>
/// </summary>
public sealed partial class PipeWireVideoSink : IVideoSink, IDisposable
{
    // Shared buffers are drawn in these; memory takes I420 besides.
    private static readonly ImmutableArray<PixelFormat> _gpuFormats =
    [
        PixelFormat.Bgra,
        PixelFormat.Rgba,
        PixelFormat.Nv12,
    ];

    private static readonly ImmutableArray<PixelFormat> _anyFormats =
    [
        PixelFormat.Bgra,
        PixelFormat.Rgba,
        PixelFormat.Nv12,
        PixelFormat.I420,
    ];

    private static readonly VideoConstraints _any = new(
        [VideoStorageKind.DmaBuf, VideoStorageKind.Cpu],
        _anyFormats,
        DrmModifiers: [VulkanEngine.LinearModifier]
    );
    private readonly PipeWireContext _context;
    private readonly string _name;
    private readonly PipeWireVideoSinkOptions _options;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly SharedPictures _shared = new();
    private readonly VulkanReadback _readback = new();
    private PipeWireVideoOutput? _output;

    // The node's size, and the format of the frames it was last handed.
    private VideoFormat _format;

    // The formats the node offers; the frames' own first.
    private ImmutableArray<PixelFormat> _offered = [];
    private Narrowed? _narrowed;
    private VideoColor _color;
    private bool _gpu;
    private VulkanEngine? _engine;
    private VulkanImage[]? _lent;
    private DrmSyncTimeline? _lentSync;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="PipeWireVideoSink"/> class: a PipeWire video node.</summary>
    /// <param name="context">A started connection to the daemon.</param>
    /// <param name="name">The node's name, as consumers list it.</param>
    /// <param name="options">Where to publish; defaults when null.</param>
    /// <param name="loggerFactory">Where the sink logs.</param>
    public PipeWireVideoSink(
        PipeWireContext context,
        string name,
        PipeWireVideoSinkOptions? options = null,
        ILoggerFactory? loggerFactory = null
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _context = context;
        _name = name;
        _options = options ?? new PipeWireVideoSinkOptions();
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<PipeWireVideoSink>();
    }

    /// <summary>
    /// Gets how long a frame takes from this node to its consumer: the delay PipeWire reports for the stream,
    /// once it is running. What the consumer adds after (OBS compositing, the display) is not counted.
    /// </summary>
    public TimeSpan? OutputLatency => Volatile.Read(ref _output)?.Time?.Delay;

    /// <inheritdoc/>
    /// <remarks>
    /// DMA-BUF frames in BGRA, RGBA or NV12 in rows, memory frames in any of the four, until a consumer
    /// settles on a format; that format alone after, in the storages it comes in. The instance changes
    /// only when the consumer's choice does.
    /// </remarks>
    public VideoConstraints Constraints
    {
        get
        {
            PipeWireVideoOutput? output = Volatile.Read(ref _output);
            if (
                output is null
                || PipeWireMapping.ToMedia(output.NegotiatedPixelFormat) is not { } picked
            )
            {
                return _any;
            }

            Narrowed? narrowed = Volatile.Read(ref _narrowed);
            if (narrowed?.Format != picked)
            {
                narrowed = new Narrowed(
                    picked,
                    new VideoConstraints(
                        _gpuFormats.Contains(picked)
                            ? [VideoStorageKind.DmaBuf, VideoStorageKind.Cpu]
                            : [VideoStorageKind.Cpu],
                        [picked],
                        DrmModifiers: [VulkanEngine.LinearModifier]
                    )
                );
                Volatile.Write(ref _narrowed, narrowed);
            }

            return narrowed.Constraints;
        }
    }

    /// <summary>Gets the node's id once the daemon has assigned one.</summary>
    public uint? NodeId => _output?.NodeId;

    /// <summary>Completes when the node has an id, which a consumer targets it by.</summary>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <returns>The node id.</returns>
    /// <exception cref="InvalidOperationException">No frame has been published yet.</exception>
    public Task<uint> WaitForNodeIdAsync(CancellationToken cancellationToken = default) =>
        (
            _output ?? throw new InvalidOperationException("The node exists from the first frame.")
        ).WaitForNodeIdAsync(cancellationToken);

    /// <inheritdoc/>
    public void OnFrame(in VideoFrame frame)
    {
        bool gpu = frame.Storage.Kind == VideoStorageKind.DmaBuf;
        PixelFormat pixels = frame.Format.PixelFormat;
        if (!_any.Accepts(frame.Storage, pixels) || (gpu && !_gpuFormats.Contains(pixels)))
        {
            throw new ArgumentException(
                $"The sink takes BGRA, RGBA or NV12 on DMA-BUFs, or those and I420 in memory; a processor makes them. The frame is {pixels} {frame.Storage.Kind}.",
                nameof(frame)
            );
        }

        PipeWireVideoOutput output;
        VideoFormat format;
        VulkanEngine? engine;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            format = new(pixels, frame.Format.VisibleRect.Width, frame.Format.VisibleRect.Height);

            // A frame in another offered format keeps the node: it is the session converting into
            // the format the consumer picked.
            if (
                _output is null
                || format.CodedSize != _format.CodedSize
                || !_offered.Contains(pixels)
                || !SameColor(frame.Color, pixels)
                || gpu != _gpu
            )
            {
                Restart(format, frame.Color, gpu, frame.Storage.Device);
            }

            _format = format;
            // ! Restart made it.
            output = _output!;
            engine = _engine;
        }

        // Frames still in a format the consumer did not pick, while the session turns to the one it did,
        // are not the node's layout.
        if (PipeWireMapping.ToMedia(output.NegotiatedPixelFormat) is { } picked && picked != pixels)
        {
            return;
        }

        if (
            gpu
            && Render(format, new Copying(this, frame), static (in _, scoped in copying) =>
                copying.Sink.CopyIntoLent(in copying.Frame)
            ) != VideoRenderResult.Unavailable
        )
        {
            return;
        }

        // A consumer reading memory, or a node of memory frames: written once into the daemon's buffer.
        // Before a consumer settles there is nothing to write into, and the frame is skipped.
        if (!output.TryBeginFrame(out PipeWireOutputFrame written))
        {
            return;
        }

        using (written)
        {
            // The buffer holds the format negotiated when it was taken; a consumer settling on another
            // between the check above and here leaves this frame unwritten.
            VideoSize size = Size(format);
            if (
                written.Pixels.IsEmpty
                || PipeWireMapping.ToMedia(written.Format) != pixels
                || written.Width != size.Width
                || written.Height != size.Height
            )
            {
                return;
            }

            if (gpu)
            {
                _ = frame.Storage.TryGetValue(out DmaBufImage image);
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    // ! Frames in GPU memory only reach a node made with a GPU.
                    _readback.Read(engine!, in image, frame.Format, written.Pixels, written.Stride);
                }
            }
            else
            {
                Write(in frame, format, written.Pixels, written.Stride);
            }

            written.Publish();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Lends a free shared buffer once a consumer has settled on shared buffers for frames of this
    /// format; unavailable before then and while it reads memory. One frame waits for the consumer at
    /// most, so a frame offered while the last one has not been taken is skipped. The renderer finishes
    /// drawing before it returns.
    /// <para>
    /// Lock order: the PipeWire loop thread takes this sink's lock under the loop lock (to back and
    /// release buffers), so the loop lock, which dequeuing and publishing take, is taken here only while
    /// this sink's lock is not held.
    /// </para>
    /// </remarks>
    public VideoRenderResult Render<TState>(
        VideoFormat format,
        scoped in TState state,
        VideoTargetRenderer<TState> render
    )
        where TState : allows ref struct
    {
        ArgumentNullException.ThrowIfNull(render);
        PipeWireVideoOutput output;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (
                _output is null
                || !_gpu
                || PipeWireMapping.ToMedia(_output.NegotiatedPixelFormat) != format.PixelFormat
                || format.CodedSize != _format.CodedSize
            )
            {
                return VideoRenderResult.Unavailable;
            }

            output = _output;
        }

        if (!output.TryBeginFrame(out PipeWireOutputFrame frame))
        {
            return output.SharesBuffers ? VideoRenderResult.Skipped : VideoRenderResult.Unavailable;
        }

        using (frame)
        {
            lock (_gate)
            {
                if (output != _output || _shared.Find(frame.BufferIndex) is not { } images)
                {
                    return VideoRenderResult.Unavailable;
                }

                // Drawn holding the lock, so the buffer's images cannot be released meanwhile. Under
                // explicit sync the target carries the frame's acquire point, which the drawing signals.
                DrmSyncTimeline? ready = frame.Acquire is { } acquire
                    ? new DrmSyncTimeline(acquire.Fd, acquire.Point, -1, 0)
                    : null;
                // ! Frames in GPU memory only reach a node made with a GPU.
                VideoTarget target = new(
                    new VideoStorage(
                        VulkanPictures.Describe(
                            images,
                            format.PixelFormat,
                            _engine!.Identity,
                            ready
                        )
                    ),
                    format
                );
                _lentSync = ready;
                _lent = images;
                try
                {
                    if (!render(in target, in state))
                    {
                        return VideoRenderResult.Unavailable;
                    }
                }
                finally
                {
                    _lent = null;
                    _lentSync = null;
                }
            }

            frame.Publish(signalAcquire: frame.Acquire is null);
            return VideoRenderResult.Rendered;
        }
    }

    /// <summary>Stops publishing and removes the node.</summary>
    public void Dispose()
    {
        PipeWireVideoOutput? output;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            output = _output;
            _output = null;
        }

        output?.Dispose();
        lock (_gate)
        {
            _shared.Clear();
            _readback.Dispose();
        }
    }

    // The visible picture of a frame in memory into the daemon's buffer: planes one after another, each
    // at the first plane's stride scaled as the plane's rows are to the first's.
    private static void Write(
        in VideoFrame frame,
        VideoFormat format,
        Span<byte> pixels,
        int stride
    )
    {
        VideoSize size = Size(format);
        var packed = PlaneLayout.Packed(format.PixelFormat, size);
        Span<Media.VideoPlane> planes = stackalloc Media.VideoPlane[packed.Count];
        int offset = 0;
        for (int plane = 0; plane < planes.Length; plane++)
        {
            int planeStride = stride * packed[plane].Stride / packed[0].Stride;
            planes[plane] = new Media.VideoPlane(offset, planeStride);
            offset += planeStride * PlaneLayout.PlaneRows(format.PixelFormat, plane, size.Height);
        }

        frame.CopyVisibleTo(pixels, new PlaneLayout(planes));
    }

    private static VideoSize Size(VideoFormat format) =>
        new(format.CodedSize.Width, format.CodedSize.Height);

    // The node's colour is its first format's. Frames in another format it offers are the session's
    // conversion of those for the consumer, in that format's colour (RGB as sRGB, without a matrix or
    // range), so they keep the node; called holding the lock.
    private bool SameColor(VideoColor color, PixelFormat pixels) =>
        pixels != _offered[0] || color == _color;

    // A node of the frame's size, colour and storage, offering its format first; called holding the lock.
    [SuppressMessage(
        "Design",
        "MA0045",
        Justification = "Stopping waits for the graph's thread, and this runs where a source or sink is stopped, which is synchronous."
    )]
    private void Restart(VideoFormat format, VideoColor color, bool gpu, GpuIdentity? device)
    {
        _output?.Dispose();
        _output = null;
        _shared.Clear();
        _format = format;
        _color = color;
        _gpu = gpu;
        _offered = [format.PixelFormat, .. _anyFormats.Where(f => f != format.PixelFormat)];
        // ! Every format offered has a PipeWire name.
        PipeWireVideoOutput output = new(
            _context,
            _name,
            format.CodedSize.Width,
            format.CodedSize.Height,
            [.. _offered.Select(f => PipeWireMapping.ToPipeWire(f)!.Value)],
            _options.FrameRate,
            PipeWireMapping.ToPipeWire(color)
        )
        {
            PushFrames = true,

            // A GPU node reads frames back for a consumer reading memory, converting them on the way in
            // one shader pass: packed RGB first there, which such consumers read best.
            HostMemoryFormats = gpu
                ?
                [
                    .. _offered
                        .Where(f => f is PixelFormat.Bgra or PixelFormat.Rgba)
                        .Concat(
                            _offered.Where(f => f is not (PixelFormat.Bgra or PixelFormat.Rgba))
                        )
                        .Select(f => PipeWireMapping.ToPipeWire(f)!.Value),
                ]
                : default,
        };
        try
        {
            if (gpu)
            {
                _engine = VulkanEngine.For(device);
                output.AllocateDmaBuf += Allocate;
                output.ReleaseDmaBuf += ReleaseShared;

                // A consumer that cannot import a shared buffer gets frames read back into memory.
                // Explicit sync where the machine has it: the GPU work drawing a frame signals the
                // buffer's acquire point and the consumer waits for it on its own GPU, so no thread here
                // waits; a consumer that does not take explicit sync gets frames finished first.
                output.HostMemoryFallback = true;
                // ! Every format offered has a PipeWire name.
                DmaBufDeviceOffer offer = new(
                    PipeWireMapping.ToPipeWire(_engine.Identity),
                    [
                        .. _offered
                            .Where(_gpuFormats.Contains)
                            .Select(f => new DmaBufFormatModifiers(
                                PipeWireMapping.ToPipeWire(f)!.Value,
                                [(long)VulkanEngine.LinearModifier]
                            )),
                    ]
                );
                output.ConnectDmaBuf([offer], PipeWireVideoOutput.ExplicitSyncAvailable);
            }
            else
            {
                output.Connect(
                    new PipeWireTarget(_options.TargetNodeId, ObjectName: null),
                    new StreamOutputOptions { AutoConnect = _options.AutoConnect, Driver = true }
                );
            }
        }
        catch
        {
            output.Dispose();
            throw;
        }

        _output = output;
        LogPublishing(
            _name,
            format.PixelFormat,
            format.CodedSize.Width,
            format.CodedSize.Height,
            gpu
        );
    }

    // Runs on the PipeWire loop thread: backs a pool buffer with images of ours, exported per plane.
    private int Allocate(
        PipeWireVideoOutput sender,
        int bufferIndex,
        int width,
        int height,
        ulong modifier,
        DrmDevice? device,
        Span<PipeWirePlane> planes
    )
    {
        lock (_gate)
        {
            PixelFormat format = PipeWireMapping.ToMedia(sender.NegotiatedPixelFormat)
                ?? PixelFormat.Bgra;
            // ! Frames in GPU memory only reach a node made with a GPU.
            ReadOnlySpan<VulkanImage> picture = _shared.Back(
                _engine!,
                bufferIndex,
                format,
                new VideoSize(width, height)
            );
            for (int i = 0; i < picture.Length; i++)
            {
                DmaBufPlane plane = picture[i].Plane;
                planes[i] = new PipeWirePlane(
                    plane.Fd,
                    (uint)plane.Offset,
                    plane.Stride,
                    (uint)(plane.Stride * picture[i].Height)
                );
            }

            return picture.Length;
        }
    }

    // A frame no processor drew into the lent buffer; called holding the lock.
    private bool CopyIntoLent(in VideoFrame frame)
    {
        // ! Frames in GPU memory only reach a node made with a GPU.
        SharedPictures.Copy(_engine!, in frame, _lent!, _lentSync);
        return true;
    }

    private void ReleaseShared(PipeWireVideoOutput sender, int bufferIndex)
    {
        lock (_gate)
        {
            _shared.Release(bufferIndex);
        }
    }

    [LoggerMessage(
        2510,
        LogLevel.Information,
        "Publishing PipeWire video node {Name}: {Format} {Width}x{Height}, shared GPU buffers: {Shared}."
    )]
    private partial void LogPublishing(
        string name,
        PixelFormat format,
        int width,
        int height,
        bool shared
    );

    // A GPU frame handed to the sink, copied into a lent buffer.
    private readonly ref struct Copying(PipeWireVideoSink sink, VideoFrame frame)
    {
        public readonly PipeWireVideoSink Sink = sink;

        public readonly VideoFrame Frame = frame;
    }

    // The constraints for the format a consumer settled on, made once per format.
    private sealed record Narrowed(PixelFormat Format, VideoConstraints Constraints);
}
