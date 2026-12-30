using Agash.StreamTransport.Media;
using Foundation;
using Metal;
using Microsoft.Extensions.Logging;
using ObjCRuntime;

namespace Agash.StreamTransport.MacOS.Metal;

/// <summary>
/// One stream's conversions on the GPU of its frames. Each input is kept until the GPU has read it and each result is
/// handed on once its command buffer completes, in order. A consumer that falls behind makes
/// <see cref="Process"/> wait, so a source sees that its frames are not taken.
/// </summary>
internal sealed partial class MetalVideoProcessor : IVideoProcessor, IVideoFrameRetainer
{
    private readonly MetalEngine _engine;
    private readonly MetalConversion _conversion;
    private readonly MetalUploads _uploads = new();
    private readonly IOSurfacePool _pool;
    private readonly ILogger _logger;
    private readonly CommandCompletions _completions = new();
    private readonly Lock _gate = new();
    private readonly Lock _delivery = new();
    private PooledSurface? _delivering;
    private bool _disposed;

    /// <summary>A processor.</summary>
    /// <param name="info">What it makes of what.</param>
    /// <param name="processing">What was asked.</param>
    /// <param name="engine">The GPU.</param>
    /// <param name="logger">Where it logs work the GPU failed.</param>
    public MetalVideoProcessor(
        VideoProcessorInfo info,
        VideoProcessing processing,
        MetalEngine engine,
        ILogger logger
    )
    {
        Info = info with { Output = info.Output with { Device = engine.Identity } };
        _logger = logger;
        _engine = engine;
        _conversion = new MetalConversion(engine, info.Output, processing);
        _pool = new IOSurfacePool(
            info.Output.PixelFormat,
            info.Output.Size,
            _conversion.Colour.Range
        );
    }

    /// <inheritdoc/>
    public VideoProcessorInfo Info { get; }

    /// <inheritdoc/>
    public void Process(in VideoFrame frame, IVideoFrameConsumer consumer)
    {
        ArgumentNullException.ThrowIfNull(consumer);
        if (frame.Storage.TryGetValue(out IOSurfaceImage image))
        {
            // The GPU reads the frame after this returns, so it is kept until then.
            VideoFrameLease input = frame.Retain();
            Convert(in frame, image, frame.Format.VisibleRect, input.Dispose, consumer);
            return;
        }

        if (frame.Storage.Kind != VideoStorageKind.Cpu)
        {
            throw new ArgumentException(
                "The frame is neither in memory nor an IOSurface.",
                nameof(frame)
            );
        }

        PooledSurface uploaded;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            uploaded = _uploads.Upload(in frame);
        }

        if (frame.Format.PixelFormat == Info.Output.PixelFormat)
        {
            // An upload alone: the surface, written by the CPU, is the result.
            using (new Holding(uploaded))
            {
                HandOn(uploaded, new Origin(in frame), frame.Color, consumer);
            }

            return;
        }

        VideoRect visible = frame.Format.VisibleRect;
        Convert(
            in frame,
            // SAFETY: the surface is held until the conversion has read it.
            unsafe(new IOSurfaceImage(uploaded.Handle, _engine.Identity)),
            new VideoRect(0, 0, visible.Width, visible.Height),
            uploaded.Release,
            consumer
        );
    }

    /// <inheritdoc/>
    /// <remarks>
    /// BGRA output is written by one compute pass, so it goes straight into a sink's surface (Syphon's) on this GPU. A
    /// target that names an event is published when the work signals it; one that names none is published as soon as
    /// this returns, so the work finishes first.
    /// </remarks>
    public bool TryProcess(in VideoFrame frame, in VideoTarget target)
    {
        VideoStreamDescription output = Info.Output;
        if (
            output.PixelFormat != PixelFormat.Bgra
            || !frame.Storage.TryGetValue(out IOSurfaceImage image)
            || !target.Storage.TryGetValue(out IOSurfaceImage into)
            || into.Device != _engine.Identity
            || target.Format.PixelFormat != PixelFormat.Bgra
            || target.Format.CodedSize != output.Size
        )
        {
            return false;
        }

        VideoFrameLease input = frame.Retain();
        _completions.Reserve();
        try
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                using NSAutoreleasePool autoreleased = new();
                using IMTLCommandBuffer commands = _engine.Begin(
                    image.SharedEvent,
                    image.SignalValue
                );
                _conversion.Encode(
                    commands,
                    SurfaceOf(image),
                    frame.Format.VisibleRect,
                    frame.Color,
                    SurfaceOf(into)
                );
                if (into.SharedEvent == 0)
                {
                    MetalEngine.Complete(commands);
                    input.Dispose();
                    _completions.Release();
                    return true;
                }

                commands.EncodeSignal(
                    Runtime.GetINativeObject<IMTLSharedEvent>(into.SharedEvent, false)!,
                    into.SignalValue
                );
                _completions.Commit(commands, failure =>
                {
                    input.Dispose();
                    if (failure is not null)
                    {
                        LogGpuFailed(failure);
                    }
                });
                return true;
            }
        }
        catch
        {
            input.Dispose();
            _completions.Release();
            throw;
        }
    }

    /// <inheritdoc/>
    /// <remarks>A consumer calls this inside OnFrame, on the delivering thread, which holds the delivery lock.</remarks>
    public VideoFrameLease Retain(in VideoFrame frame)
    {
        PooledSurface surface = _delivering
            ?? throw new InvalidOperationException("Frames are retained only while delivered.");
        surface.Hold();
        return new IOSurfaceFrameLease(in frame, surface);
    }

    /// <summary>
    /// Ends the processor. Work in flight completes on its own: its surfaces outlive the pools they came from, and its
    /// results are dropped.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                Volatile.Write(ref _disposed, true);
                _pool.Dispose();
                _uploads.Dispose();
            }
        }
    }

    private static IOSurface.IOSurface SurfaceOf(IOSurfaceImage image) =>
        Runtime.GetINativeObject<IOSurface.IOSurface>(image.Surface, false)!;

    // Converts on the GPU into a pooled surface and hands the result on once the work completes; release lets go of
    // the input then, or when the work cannot be submitted.
    private void Convert(
        in VideoFrame frame,
        IOSurfaceImage image,
        VideoRect visible,
        Action release,
        IVideoFrameConsumer consumer
    )
    {
        PooledSurface? output = null;
        _completions.Reserve();
        try
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                // Metal hands back autoreleased objects; frames arrive on threads AppKit does not drain.
                using NSAutoreleasePool autoreleased = new();
                PooledSurface surface = output = _pool.Rent();
                using IMTLCommandBuffer commands = _engine.Begin(
                    image.SharedEvent,
                    image.SignalValue
                );
                _conversion.Encode(
                    commands,
                    SurfaceOf(image),
                    visible,
                    frame.Color,
                    surface.Surface
                );
                Origin origin = new(in frame);
                _completions.Commit(commands, failure =>
                {
                    release();
                    Finish(surface, origin, failure, consumer);
                });
            }
        }
        catch
        {
            output?.Release();
            release();
            _completions.Release();
            throw;
        }
    }

    // Runs once a conversion completed, in submission order, on a pool thread, where nothing above can catch a
    // failure: the frame is dropped.
    private void Finish(
        PooledSurface surface,
        Origin origin,
        string? failure,
        IVideoFrameConsumer consumer
    )
    {
        using Holding held = new(surface);
        if (failure is not null)
        {
            LogGpuFailed(failure);
            return;
        }

        try
        {
            HandOn(surface, origin, _conversion.Colour, consumer);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogConsumerFailed(exception);
        }
    }

    // A finished surface to the consumer: on the GPU, where the consumer may keep it, or read in place for one in
    // memory, which copies what it keeps.
    private void HandOn(
        PooledSurface surface,
        Origin origin,
        VideoColor colour,
        IVideoFrameConsumer consumer
    )
    {
        VideoStreamDescription described = Info.Output;
        VideoFormat format = new(
            described.PixelFormat,
            described.Size.Width,
            described.Size.Height
        );
        lock (_delivery)
        {
            if (Volatile.Read(ref _disposed))
            {
                return;
            }

            if (described.Storage == VideoStorageKind.Cpu)
            {
                using SurfaceMemory memory = new(surface.Surface, described.PixelFormat);
                VideoFrame read = new(
                    new CpuImage(memory.Layout),
                    format,
                    origin.Timestamp,
                    memory.Bytes,
                    color: colour,
                    orientation: origin.Orientation,
                    duration: origin.Duration
                );
                consumer.OnFrame(in read);
                return;
            }

            VideoFrame result = new(
                // SAFETY: the surface is held while the frame is delivered, and by each frame kept.
                new VideoStorage(unsafe(new IOSurfaceImage(surface.Handle, _engine.Identity))),
                format,
                origin.Timestamp,
                color: colour,
                orientation: origin.Orientation,
                duration: origin.Duration,
                retainer: this
            );
            _delivering = surface;
            try
            {
                consumer.OnFrame(in result);
            }
            finally
            {
                _delivering = null;
            }
        }
    }

    [LoggerMessage(2440, LogLevel.Error, "A Metal conversion failed on the GPU: {Failure}")]
    private partial void LogGpuFailed(string failure);

    [LoggerMessage(
        2441,
        LogLevel.Error,
        "The consumer of a converted frame failed; the frame is dropped."
    )]
    private partial void LogConsumerFailed(Exception exception);

    // Lets go of a surface at the end of a scope.
    private readonly ref struct Holding(PooledSurface surface) : IDisposable
    {
        public void Dispose() => surface.Release();
    }

    // What a result carries over from its input once the input is gone.
    private readonly record struct Origin(
        MediaTimestamp Timestamp,
        VideoOrientation Orientation,
        TimeSpan Duration
    )
    {
        public Origin(in VideoFrame frame)
            : this(frame.Timestamp, frame.Orientation, frame.Duration) { }
    }
}
