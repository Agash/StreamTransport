using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Agash.StreamTransport.Linux.Vulkan;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PipeWire.NET;
using PipeWire.NET.Media;
using Vortice.Vulkan;
using PipeWireFormat = PipeWire.NET.Media.PixelFormat;
using PipeWireFrame = PipeWire.NET.Media.VideoFrame;
using PixelFormat = Agash.StreamTransport.Media.PixelFormat;
using VideoFrame = Agash.StreamTransport.Media.VideoFrame;

namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>
/// Frames of a PipeWire video node: another application's output (OBS, VTube Studio, a compositor's
/// screen capture), or a camera, which PipeWire serves as a node. A GPU producer's frames stay on the
/// GPU: when the consumer takes DMA-BUFs, the capture offers to share buffers on this source's GPU in
/// each format it imports (BGRA, and NV12 as a video producer such as a decoder makes it), in the
/// consumer's order and the layouts it can import, and each frame is the producer's own buffer while a
/// consumer's call lasts. Producers that cannot share, cameras among them, fall back to memory in any format read here.
/// A consumer that keeps a frame gets a copy, on the GPU for a shared buffer. One stream serves every
/// connected consumer and runs while any is connected.
/// </summary>
/// <remarks>The application owns the <see cref="PipeWireContext"/>, one connection to the daemon.</remarks>
public sealed partial class PipeWireVideoSource : IVideoSource, IDisposable
{
    private static readonly PixelFormat[] _readable =
    [
        PixelFormat.Bgra,
        PixelFormat.Rgba,
        PixelFormat.Nv12,
        PixelFormat.I420,
    ];

    private readonly PipeWireContext _context;
    private readonly PipeWireVideoSourceOptions _options;
    private readonly ILogger _logger;
    private readonly VideoConsumers _consumers;
    private PipeWireVideoCapture? _capture;
    private VulkanEngine? _engine;
    private PipeWireFormat? _refused;
    private BufferRetainer? _retainer;

    /// <summary>Initializes a new instance of the <see cref="PipeWireVideoSource"/> class: a source of a PipeWire node's frames.</summary>
    /// <param name="context">A started connection to the daemon.</param>
    /// <param name="options">What to capture; defaults when null.</param>
    /// <param name="loggerFactory">Where the source logs.</param>
    public PipeWireVideoSource(
        PipeWireContext context,
        PipeWireVideoSourceOptions? options = null,
        ILoggerFactory? loggerFactory = null
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _options = options ?? new PipeWireVideoSourceOptions();
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<PipeWireVideoSource>();
        _consumers = new VideoConsumers(Run, LogConsumerFailed);
    }

    /// <summary>Gets the capture's node id once the daemon has assigned one.</summary>
    public uint? NodeId => _capture?.NodeId;

    /// <inheritdoc/>
    /// <remarks>
    /// A consumer that takes DMA-BUFs is offered the producer's shared buffers; the formats it
    /// accepts are asked for first in memory, then the rest this source reads: BGRA, RGBA, NV12 and I420.
    /// </remarks>
    public IDisposable Connect(IVideoFrameConsumer consumer, VideoConstraints constraints) =>
        _consumers.Connect(consumer, constraints);

    /// <summary>Stops capturing and disconnects every consumer.</summary>
    public void Dispose() => _consumers.Dispose();

    private static MediaTimestamp Timestamp(in PipeWireFrame frame) =>
        PipeWireMapping.Timestamp(
            frame.PresentationTimestampNs,
            frame.QueuedTimeNs,
            MediaClock.System.Now
        );

    // The stream is negotiated for the first consumer and serves those that join it.
    [SuppressMessage(
        "Design",
        "MA0045",
        Justification = "Stopping waits for the graph's thread, and this runs where a source or sink is stopped, which is synchronous."
    )]
    private void Run(ImmutableArray<VideoConstraints> connected)
    {
        if (!connected.IsEmpty)
        {
            _capture ??= Start(connected[0]);
        }
        else
        {
            _capture?.Dispose();
            _capture = null;
        }
    }

    [SuppressMessage(
        "Design",
        "MA0045",
        Justification = "Stopping waits for the graph's thread, and this runs where a source or sink is stopped, which is synchronous."
    )]
    private PipeWireVideoCapture Start(VideoConstraints constraints)
    {
        List<PipeWireFormat> preferred = [];
        foreach (PixelFormat format in constraints.PixelFormats.Concat(_readable))
        {
            if (
                _readable.Contains(format)
                && PipeWireMapping.ToPipeWire(format) is { } mapped
                && !preferred.Contains(mapped)
            )
            {
                preferred.Add(mapped);
            }
        }

        DmaBufDeviceOffer? offer = constraints.Storages.Contains(VideoStorageKind.DmaBuf)
            ? Offer()
            : null;

        // Explicit sync where the producer agrees, waited for on the GPU that reads the frame: the
        // capture hands frames on at once with their acquire point, and lets the buffer go only when the
        // frame is let go, which GPU readers do once their work has run.
        PipeWireVideoCapture capture = new(_context, _options.NodeName) { WaitAcquireOnGpu = true };
        capture.FrameReady += Deliver;
        _retainer = new BufferRetainer(capture);
        try
        {
            capture.Connect(
                new PipeWireTarget(_options.TargetNodeId, _options.TargetObject),
                new VideoCaptureOptions
                {
                    PreferredFormats = [.. preferred],
                    StayWithTheSource = _options.StayWithTheSource,
                    PreferredWidth = _options.PreferredSize.Width,
                    PreferredHeight = _options.PreferredSize.Height,
                    PreferredFrameRate = _options.PreferredFrameRate,
                    RequestExplicitSync = offer is not null,
                    DeviceOffers = offer is { } o ? [o] : [],
                }
            );
        }
        catch
        {
            capture.Dispose();
            throw;
        }

        LogCapturing(
            _options.TargetObject
                ?? _options.TargetNodeId?.ToString(CultureInfo.InvariantCulture)
                ?? "the default node",
            offer is not null
        );
        return capture;
    }

    // The buffers this source's GPU imports, in the layouts it can sample and copy from: BGRA as one
    // image, NV12 as one single- and one two-channel image over its planes, so in the layouts both take.
    private DmaBufDeviceOffer? Offer()
    {
        try
        {
            _engine ??= VulkanEngine.For(_options.Device);
        }
        catch (InvalidOperationException exception)
        {
            LogNoGpu(exception);
            return null;
        }

        const VkFormatFeatureFlags Needed =
            VkFormatFeatureFlags.SampledImage | VkFormatFeatureFlags.TransferSrc;
        ulong[] bgra = _engine.Gpu.Modifiers(VkFormat.B8G8R8A8Unorm, Needed);
        ulong[] nv12 =
        [
            .. _engine
                .Gpu.Modifiers(VkFormat.R8Unorm, Needed)
                .Intersect(_engine.Gpu.Modifiers(VkFormat.R8G8Unorm, Needed)),
        ];
        List<DmaBufFormatModifiers> formats = [];
        if (bgra.Length > 0)
        {
            formats.Add(
                new DmaBufFormatModifiers(PipeWireFormat.Bgra, [.. bgra.Select(m => (long)m)])
            );
        }

        if (nv12.Length > 0)
        {
            formats.Add(
                new DmaBufFormatModifiers(PipeWireFormat.Nv12, [.. nv12.Select(m => (long)m)])
            );
        }

        if (formats.Count == 0)
        {
            return null;
        }

        return new DmaBufDeviceOffer(PipeWireMapping.ToPipeWire(_engine.Identity), [.. formats]);
    }

    // Runs on the PipeWire loop thread; the frame is the producer's buffer, read in place.
    private void Deliver(PipeWireVideoCapture sender, PipeWireFrame frame)
    {
        PixelFormat? format = PipeWireMapping.ToMedia(frame.Format);
        if (
            format is { } shared
            && frame.BufferType == PipeWireBufferType.DmaBuf
            && _engine is not null
            && frame.Planes.Length > 0
        )
        {
            DeliverShared(in frame, shared);
        }
        else if (format is { } mapped && frame.HostPlaneCount >= PlaneLayout.PlaneCount(mapped))
        {
            DeliverMapped(in frame, mapped);
        }
        else if (_refused != frame.Format)
        {
            _refused = frame.Format;
            LogUnsupported(frame.Format, frame.BufferType);
        }
    }

    private void DeliverShared(in PipeWireFrame frame, PixelFormat format)
    {
        Span<DmaBufPlane> planes = stackalloc DmaBufPlane[frame.Planes.Length];
        for (int i = 0; i < planes.Length; i++)
        {
            planes[i] = new DmaBufPlane(
                (int)frame.Planes[i].Fd,
                (int)frame.Planes[i].Offset,
                frame.Planes[i].Stride
            );
        }

        // Under explicit sync the frame carries its acquire point, which readers wait for on their GPU.
        DrmSyncTimeline? ready = frame.SyncTimeline is { AcquireFd: >= 0 } timeline
            ? new DrmSyncTimeline(timeline.AcquireFd, timeline.AcquirePoint, -1, 0)
            : null;
        // ! A frame in DMA-BUFs only arrives after the GPU's modifiers were offered.
        VideoFrame video = new(
            new VideoStorage(
                new DmaBufImage(planes, frame.DrmFourcc, frame.Modifier, _engine!.Identity, ready)
            ),
            new VideoFormat(format, frame.Width, frame.Height),
            Timestamp(in frame),
            color: PipeWireMapping.ToMedia(frame.Color, format),
            retainer: _retainer
        );
        _consumers.Deliver(in video);
    }

    private void DeliverMapped(in PipeWireFrame frame, PixelFormat format)
    {
        int count = PlaneLayout.PlaneCount(format);
        var video = VideoFrame.FromPlanes(
            new VideoFormat(format, frame.Width, frame.Height),
            Timestamp(in frame),
            frame.GetHostPlane(0),
            frame.GetHostStride(0),
            count > 1 ? frame.GetHostPlane(1) : default,
            count > 1 ? frame.GetHostStride(1) : 0,
            count > 2 ? frame.GetHostPlane(2) : default,
            count > 2 ? frame.GetHostStride(2) : 0,
            color: PipeWireMapping.ToMedia(frame.Color, format)
        );
        _consumers.Deliver(in video);
    }

    [LoggerMessage(
        2500,
        LogLevel.Information,
        "Capturing PipeWire video from {Target}; sharing GPU buffers: {Shared}."
    )]
    private partial void LogCapturing(string target, bool shared);

    [LoggerMessage(
        2501,
        LogLevel.Warning,
        "PipeWire video in {Format} ({BufferType}) is not read by this source; its frames are skipped."
    )]
    private partial void LogUnsupported(PipeWireFormat format, PipeWireBufferType bufferType);

    [LoggerMessage(2502, LogLevel.Warning, "A consumer failed to take a PipeWire frame.")]
    private partial void LogConsumerFailed(Exception exception);

    [LoggerMessage(
        2503,
        LogLevel.Warning,
        "No GPU here shares DMA-BUFs; PipeWire video is read from memory."
    )]
    private partial void LogNoGpu(Exception exception);

    // A kept shared-buffer frame holds the producer's buffer, so the frame stays the producer's memory,
    // read in place, until its lease is released. Retaining works from the consumer's call, inside the
    // capture's handler, as frames are meant to be kept.
    private sealed class BufferRetainer(PipeWireVideoCapture capture) : IVideoFrameRetainer
    {
        public VideoFrameLease Retain(in VideoFrame frame) =>
            new HeldFrameLease(in frame, capture.HoldCurrentFrame());
    }

    private sealed class HeldFrameLease(in VideoFrame frame, PipeWireFrameHold hold)
        : VideoFrameLease(
            frame.Storage,
            frame.Format,
            frame.Timestamp,
            frame.Color,
            frame.Orientation,
            frame.Duration
        )
    {
        protected override void Release() => hold.Dispose();
    }
}
