using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>One stream's conversions, on the GPU of its frames.</summary>
/// <param name="info">What it makes of what.</param>
/// <param name="processing">What was asked.</param>
internal sealed class D3D12VideoProcessor(VideoProcessorInfo info, VideoProcessing processing)
    : IVideoProcessor,
        IVideoFrameRetainer
{
    private readonly Lock _gate = new();
    private readonly Queue<(VideoFrameLease Input, ulong Done)> _reading = new();
    private Gpu? _gpu;
    private D3D12TexturePool? _uploaded;
    private PooledTexture? _delivering;
    private bool _disposed;

    /// <inheritdoc/>
    public VideoProcessorInfo Info { get; } = info;

    /// <inheritdoc/>
    public void Process(in VideoFrame frame, IVideoFrameConsumer consumer)
    {
        ArgumentNullException.ThrowIfNull(consumer);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (frame.Storage.TryGetValue(out D3D12Image image))
            {
                Convert(in frame, image, consumer);
            }
            else if (frame.Storage.Kind != VideoStorageKind.Cpu)
            {
                throw new ArgumentException(
                    "The frame is neither in memory nor a Direct3D 12 texture.",
                    nameof(frame)
                );
            }
            else if (Info.Output.PixelFormat == frame.Format.PixelFormat)
            {
                Upload(in frame, consumer);
            }
            else
            {
                UploadAndConvert(in frame, consumer);
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// RGB output is written by one compute pass, so it goes straight into a sink's texture (Spout's shared
    /// texture) on this device; NV12 output goes into textures of its own.
    /// </remarks>
    public bool TryProcess(in VideoFrame frame, in VideoTarget target)
    {
        VideoStreamDescription output = Info.Output;
        if (
            output.PixelFormat == PixelFormat.Nv12
            || !frame.Storage.TryGetValue(out D3D12Image image)
            || !target.Storage.TryGetValue(out D3D12Image into)
            || into.Subresource != 0
            || target.Format.PixelFormat != output.PixelFormat
            || target.Format.CodedSize != output.Size
        )
        {
            return false;
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Gpu gpu = Of(D3D12Engine.TextureOf(image));
            ComPtr<ID3D12Resource> texture = D3D12Engine.TextureOf(into);
            if (!gpu.Engine.Owns(texture))
            {
                return false;
            }

            gpu.Engine.WaitForProducer(into.Sync);
            (ulong done, _) = Read(gpu, in frame, image, texture, output: null);

            // The sink publishes after its queue has waited for the drawing; a target that names no queue
            // is published as soon as this returns, so the drawing finishes first.
            if (into.Sync.ReleaseQueue != 0)
            {
                gpu.Engine.ReleaseTo(into.Sync, done);
            }
            else
            {
                gpu.Engine.WaitFor(done);
            }

            return true;
        }
    }

    /// <inheritdoc/>
    /// <remarks>A consumer calls this inside OnFrame, on the processing thread that holds the lock.</remarks>
    public VideoFrameLease Retain(in VideoFrame frame)
    {
        PooledTexture texture = _delivering
            ?? throw new InvalidOperationException("Frames are retained only while delivered.");
        texture.Hold();
        return D3D12FrameLease.Of(in frame, texture);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_gpu is not null)
            {
                _gpu.Engine.WaitFor(_gpu.Engine.Submitted);
                ReleaseFinishedInputs(_gpu.Engine);
                _uploaded?.Dispose();
                _gpu.Dispose();
            }
        }
    }

    private void Convert(in VideoFrame frame, D3D12Image image, IVideoFrameConsumer consumer)
    {
        Gpu gpu = Of(D3D12Engine.TextureOf(image));
        PooledTexture output = gpu.Outputs.Rent();
        try
        {
            (ulong done, VideoColor colour) = Read(gpu, in frame, image, output.Texture, output);
            Deliver(gpu, output, done, colour, in frame, consumer);
        }
        finally
        {
            output.Release();
        }
    }

    // Submits the conversion of a frame the GPU reads after this returns. A producer that finishes a release queue
    // before reusing the texture lends it for as long as that queue waits for the read; any other producer's
    // frame is kept until it is read, since the producer may reuse what it lent once the call is over.
    private (ulong Done, VideoColor Colour) Read(
        Gpu gpu,
        in VideoFrame frame,
        D3D12Image image,
        ComPtr<ID3D12Resource> texture,
        PooledTexture? output
    )
    {
        ReleaseFinishedInputs(gpu.Engine);
        if (image.Sync.ReleaseQueue != 0)
        {
            gpu.Engine.WaitForProducer(image.Sync);
            (ulong Done, VideoColor Colour) read = Submit(in frame, image);
            gpu.Engine.ReleaseTo(image.Sync, read.Done);
            return read;
        }

        VideoFrameLease kept = frame.Retain();
        try
        {
            VideoFrame held = kept.Frame;
            _ = held.Storage.TryGetValue(out D3D12Image own);
            gpu.Engine.WaitForProducer(own.Sync);
            (ulong Done, VideoColor Colour) read = Submit(in held, own);
            _reading.Enqueue((kept, read.Done));
            return read;
        }
        catch
        {
            kept.Dispose();
            throw;
        }

        (ulong Done, VideoColor Colour) Submit(in VideoFrame from, D3D12Image at) =>
            Info.Output.PixelFormat == PixelFormat.Nv12 && output is not null
                ? gpu.Conversion.ToYuv(in from, at, output)
                : gpu.Conversion.ToRgb(in from, at, texture);
    }

    // RGB in memory as it is, in a texture.
    private void Upload(in VideoFrame frame, IVideoFrameConsumer consumer)
    {
        Gpu gpu = ForMemory();
        PooledTexture output = gpu.Outputs.Rent();
        try
        {
            ulong done = gpu.Uploads.Upload(in frame, output.Texture);
            Deliver(gpu, output, done, frame.Color, in frame, consumer);
        }
        finally
        {
            output.Release();
        }
    }

    // RGB in memory, uploaded into a texture of its own and converted as a frame on the GPU. The texture is lent
    // with the engine's own queue as its release queue, so it is read in place, and the next upload into it is a
    // copy on that queue, which runs after this frame's reads.
    private void UploadAndConvert(in VideoFrame frame, IVideoFrameConsumer consumer)
    {
        Gpu gpu = ForMemory();
        VideoSize size = new(frame.Format.VisibleRect.Width, frame.Format.VisibleRect.Height);
        DXGI_FORMAT format = D3D12Conversion.FormatOf(frame.Format.PixelFormat);
        if (_uploaded?.Fits(format, size) != true)
        {
            _uploaded?.Dispose();
            _uploaded = new D3D12TexturePool(
                gpu.Engine,
                format,
                size.Width,
                size.Height,
                shaderWritten: false
            );
        }

        PooledTexture texture = _uploaded.Rent();
        try
        {
            D3D12Image image = gpu.Engine.ImageOf(
                texture.Texture,
                gpu.Uploads.Upload(in frame, texture.Texture),
                readOnQueue: true
            );
            VideoFrame uploaded = new(
                new VideoStorage(image),
                new VideoFormat(frame.Format.PixelFormat, size.Width, size.Height),
                frame.Timestamp,
                color: frame.Color,
                orientation: frame.Orientation,
                duration: frame.Duration
            );
            Convert(in uploaded, image, consumer);
        }
        finally
        {
            texture.Release();
        }
    }

    // Hands an output on, where the consumer takes it.
    private void Deliver(
        Gpu gpu,
        PooledTexture output,
        ulong done,
        VideoColor colour,
        in VideoFrame frame,
        IVideoFrameConsumer consumer
    )
    {
        VideoStreamDescription described = Info.Output;
        VideoFormat format = new(
            described.PixelFormat,
            described.Size.Width,
            described.Size.Height
        );
        if (described.Storage == VideoStorageKind.Cpu)
        {
            gpu.Readback.Deliver(output.Texture, format, colour, in frame, consumer);
            return;
        }

        VideoFrame result = new(
            described.Storage == VideoStorageKind.D3D11
                ? new VideoStorage(
                    // SAFETY: the output holds its texture, and the processor its fence.
                    unsafe(
                        new D3D11Image(
                            output.Shared.Address,
                            0,
                            gpu.Engine.Adapter,
                            new D3D11Sync(D3D11SyncKind.Fence, gpu.BridgedFence.Address, done)
                        )
                    )
                )
                : new VideoStorage(gpu.Engine.ImageOf(output.Texture, done)),
            format,
            frame.Timestamp,
            color: colour,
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

    // What the stream's work runs on, on the GPU the output asks for: frames in memory are on none.
    private Gpu ForMemory()
    {
        if (_gpu is null)
        {
            using ComPtr<ID3D12Device> device = D3D12Devices.Create(Info.Output.Device);
            _gpu = new Gpu(device, Info.Output, processing);
        }

        return _gpu;
    }

    // What the stream's work runs on, on the device of its frames.
    private Gpu Of(ComPtr<ID3D12Resource> texture)
    {
        using ComPtr<ID3D12Device> device = D3D12Engine.DeviceOf(texture);
        _gpu ??= new Gpu(device, Info.Output, processing);
        return _gpu.Engine.Device == device
            ? _gpu
            : throw new ArgumentException(
                "The frame is on another device than the stream's earlier frames.",
                nameof(texture)
            );
    }

    private void ReleaseFinishedInputs(D3D12Engine engine)
    {
        ulong completed = engine.Completed;
        while (
            _reading.TryPeek(out (VideoFrameLease Input, ulong Done) oldest)
            && oldest.Done <= completed
        )
        {
            _ = _reading.Dequeue();
            oldest.Input.Dispose();
        }
    }

    // An engine, and what the stream uses on it.
    private sealed class Gpu : IDisposable
    {
        public Gpu(
            ComPtr<ID3D12Device> device,
            VideoStreamDescription output,
            VideoProcessing processing
        )
        {
            Engine = new D3D12Engine(device);
            D3D11Bridge? bridge =
                output.Storage == VideoStorageKind.D3D11 ? D3D11Bridge.For(Engine.Adapter) : null;
            BridgedFence = bridge?.OpenFence(Engine.Device, Engine.Fence) ?? default;
            Outputs = new D3D12TexturePool(
                Engine,
                D3D12Conversion.FormatOf(output.PixelFormat),
                output.Size.Width,
                output.Size.Height,
                bridge: bridge
            );
            Conversion = new D3D12Conversion(Engine, output, processing);
            Uploads = new D3D12Uploads(Engine);
            Readback = new D3D12Readback(Engine);
        }

        public D3D12Engine Engine { get; }

        public D3D12TexturePool Outputs { get; }

        public D3D12Conversion Conversion { get; }

        public D3D12Uploads Uploads { get; }

        public D3D12Readback Readback { get; }

        /// <summary>Gets the engine's fence on the Direct3D 11 bridge; none without one.</summary>
        public ComPtr<ID3D11Fence> BridgedFence { get; }

        public void Dispose()
        {
            Outputs.Dispose();
            Conversion.Dispose();
            Uploads.Dispose();
            Readback.Dispose();
            BridgedFence.Dispose();
            Engine.Dispose();
        }
    }
}
