using Agash.StreamTransport.Media;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>One stream's conversions on the GPU of its frames.</summary>
internal sealed class VulkanVideoProcessor : IVideoProcessor, IVideoFrameRetainer
{
    private readonly VulkanEngine _engine;
    private readonly VulkanConversion _conversion;
    private readonly VulkanUploads _uploads;
    private readonly VulkanReadback _readback = new();
    private readonly DmaBufPool _pool;
    private readonly Lock _gate = new();
    private PooledDmaBuf? _delivering;
    private ulong _submitted;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="VulkanVideoProcessor"/> class: a processor.</summary>
    /// <param name="info">What it makes of what.</param>
    /// <param name="processing">What was asked.</param>
    /// <param name="engine">The GPU.</param>
    public VulkanVideoProcessor(
        VideoProcessorInfo info,
        VideoProcessing processing,
        VulkanEngine engine
    )
    {
        Info = info with { Output = info.Output with { Device = engine.Identity } };
        _engine = engine;
        _conversion = new VulkanConversion(engine, info.Output, processing);
        _uploads = new VulkanUploads(engine);
        _pool = new DmaBufPool(engine, info.Output.PixelFormat, info.Output.Size);
    }

    /// <inheritdoc/>
    public VideoProcessorInfo Info { get; }

    /// <inheritdoc/>
    public void Process(in VideoFrame frame, IVideoFrameConsumer consumer)
    {
        ArgumentNullException.ThrowIfNull(consumer);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            PooledDmaBuf output = _pool.Rent();
            try
            {
                if (frame.Storage.TryGetValue(out DmaBufImage image))
                {
                    _submitted = Convert(in frame, in image, output);
                }
                else if (frame.Storage.Kind == VideoStorageKind.Cpu)
                {
                    _submitted = UploadAndConvert(in frame, output);
                }
                else
                {
                    throw new ArgumentException(
                        "The frame is neither in memory nor a DMA-BUF.",
                        nameof(frame)
                    );
                }

                Deliver(output, in frame, consumer);
            }
            finally
            {
                output.Release();
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// RGB output is written by one compute pass, so it goes straight into a sink's DMA-BUF (a PipeWire buffer) on
    /// this GPU; NV12 output goes into pictures of its own.
    /// </remarks>
    public bool TryProcess(in VideoFrame frame, in VideoTarget target)
    {
        VideoStreamDescription output = Info.Output;
        if (
            output.PixelFormat == PixelFormat.Nv12
            || !frame.Storage.TryGetValue(out DmaBufImage image)
            || !target.Storage.TryGetValue(out DmaBufImage into)
            || into.Device != _engine.Identity
            || into.PlaneCount != 1
            || into.Modifier != VulkanEngine.LinearModifier
            || target.Format.PixelFormat != output.PixelFormat
            || target.Format.CodedSize != output.Size
        )
        {
            return false;
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // Imported as RGBA whatever the memory order, since that is what every GPU can write.
            ImportCache.Lease lease = _engine.Imports.Import(
                in into,
                PixelFormat.Rgba,
                output.Size,
                VkImageUsageFlags.Storage
            );
            using VulkanBatch batch = _engine.Queue.BeginWith(lease);
            batch.WaitFor(in image);
            if (into.Sync is { } ready)
            {
                // The target's consumer waits for the drawing on its GPU. Nothing waits here, so the input is held
                // until the drawing has read it.
                batch.Then(frame.Retain());
                batch.Signal(in ready);
                _conversion.ToRgb(in batch, in image, frame.Format, frame.Color, lease.Planes[0]);
                _submitted = batch.Submit();
                return true;
            }

            batch.WaitFor(in into, write: true);
            _conversion.ToRgb(in batch, in image, frame.Format, frame.Color, lease.Planes[0]);
            _submitted = batch.Submit();
            _engine.Queue.Wait(_submitted);
            return true;
        }
    }

    /// <inheritdoc/>
    /// <remarks>A consumer calls this inside OnFrame, on the processing thread that holds the lock.</remarks>
    public VideoFrameLease Retain(in VideoFrame frame)
    {
        PooledDmaBuf picture = _delivering
            ?? throw new InvalidOperationException("Frames are retained only while delivered.");
        picture.Hold();
        return DmaBufFrameLease.Of(in frame, picture);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                // The pool's pictures may still be written by the last batch.
                _engine.Queue.Wait(_submitted);
            }
            catch (VkException) when (_engine.Queue.IsLost)
            {
                // On a lost GPU nothing is written any more, so the pictures can go.
            }

            _pool.Dispose();
            _uploads.Dispose();
            _readback.Dispose();
        }
    }

    // Records the conversion of a frame and runs it without waiting: the batch waits on the GPU for the frame's
    // producer, and the frame is kept until the batch has run.
    private ulong Convert(in VideoFrame frame, in DmaBufImage image, PooledDmaBuf output)
    {
        using VulkanBatch batch = _engine.Queue.BeginWith(frame.Retain());
        batch.WaitFor(in image);
        if (Info.Output.PixelFormat == PixelFormat.Nv12)
        {
            _conversion.ToYuv(in batch, in image, frame.Format, output);
        }
        else
        {
            _conversion.ToRgb(in batch, in image, frame.Format, frame.Color, output.Planes[0]);
        }

        return batch.Submit();
    }

    // Records the upload of a picture in memory and its conversion as one batch, and runs it without waiting.
    private ulong UploadAndConvert(in VideoFrame frame, PooledDmaBuf output)
    {
        VulkanUploads.Staged staged = _uploads.Stage(in frame);
        VulkanBatch batch;
        try
        {
            batch = _engine.Queue.Begin();
        }
        catch
        {
            staged.Discard();
            throw;
        }

        using (batch)
        {
            VulkanImage source = VulkanUploads.Record(in batch, staged);
            _conversion.ToYuv(
                in batch,
                source,
                new VideoRect(0, 0, source.Width, source.Height),
                output
            );
            batch.Release(source);
            return batch.Submit();
        }
    }

    private void Deliver(PooledDmaBuf output, in VideoFrame frame, IVideoFrameConsumer consumer)
    {
        VideoStreamDescription described = Info.Output;
        VideoFormat format = new(
            described.PixelFormat,
            described.Size.Width,
            described.Size.Height
        );
        if (described.Storage == VideoStorageKind.Cpu)
        {
            // From the staging memory the read-back is kept in; a consumer that keeps the frame copies it.
            ReadOnlySpan<byte> bytes = _readback.Read(
                _engine,
                output,
                format.PixelFormat,
                format.CodedSize
            );
            VideoFrame read = new(
                new CpuImage(PlaneLayout.Packed(format.PixelFormat, format.CodedSize)),
                format,
                frame.Timestamp,
                bytes,
                color: _conversion.Colour,
                orientation: frame.Orientation,
                duration: frame.Duration
            );
            consumer.OnFrame(in read);
            return;
        }

        // Handed on at once: the frame carries the point the GPU signals once it is written.
        VideoFrame result = new(
            new VideoStorage(output.Describe(_engine.Identity, _engine.Queue.Ready(_submitted))),
            format,
            frame.Timestamp,
            color: _conversion.Colour,
            orientation: frame.Orientation,
            duration: frame.Duration,
            retainer: this
        );
        _delivering = output;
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
