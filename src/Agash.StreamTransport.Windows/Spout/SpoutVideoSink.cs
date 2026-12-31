using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Direct3D12;
using Agash.StreamTransport.Windows.Native;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spout2.NET;

namespace Agash.StreamTransport.Windows.Spout;

/// <summary>
/// Publishes frames as a Spout sender. It takes 8-bit BGRA or RGBA Direct3D 12 textures on its GPU, and
/// lends Spout's shared texture for a processor to draw a frame straight into
/// (<see cref="Render{TState}"/>); a frame handed to <see cref="OnFrame"/> is copied into it on the GPU
/// before the call returns.
/// </summary>
public sealed partial class SpoutVideoSink : IVideoSink, IDisposable
{
    private readonly D3D12Engine _engine;
    private readonly SpoutD3D12Device _device;
    private readonly SpoutSender<D3D12Texture> _sender;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="SpoutVideoSink"/> class: a Spout sender on a GPU.</summary>
    /// <param name="name">The sender's name, as receivers list it.</param>
    /// <param name="adapter">The GPU to share on; null for the system's default GPU.</param>
    /// <param name="loggerFactory">Where the sink and Spout log.</param>
    public SpoutVideoSink(
        string name,
        GpuIdentity? adapter = null,
        ILoggerFactory? loggerFactory = null
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ILoggerFactory loggers = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = loggers.CreateLogger<SpoutVideoSink>();
        using ComPtr<ID3D12Device> device = D3D12Devices.Create(adapter);
        _engine = new D3D12Engine(device, direct: true);
        // SAFETY: the engine's device and queue live until Dispose, after Spout has let go of them.
        _device =
            unsafe(
            SpoutD3D12Device.FromDevice(
                _engine.Device.Address,
                _engine.Queue.Address,
                new SpoutDeviceOptions { LoggerFactory = loggers }
            )
        );
        _sender = _device.CreateSender(name, new SpoutSenderOptions { ShaderWritable = true });
        Constraints = new VideoConstraints(
            [VideoStorageKind.D3D12],
            [PixelFormat.Bgra, PixelFormat.Rgba],
            _engine.Adapter
        );
    }

    /// <inheritdoc/>
    public VideoConstraints Constraints { get; }

    /// <summary>Gets the sender's name.</summary>
    public string Name => _sender.Name;

    /// <inheritdoc/>
    public void OnFrame(in VideoFrame frame)
    {
        if (!frame.Storage.TryGetValue(out D3D12Image image) || image.Adapter != _engine.Adapter)
        {
            throw new ArgumentException(
                $"The sink takes Direct3D 12 textures on its own GPU ({_engine.Adapter}); a processor makes them. The frame is {frame.Storage.Kind} on {frame.Storage.Device}.",
                nameof(frame)
            );
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // Spout's copy runs on the engine's queue, so the queue waits for the frame's producer first.
            _engine.WaitForProducer(image.Sync);
            // SAFETY: the frame's texture is alive during the call.
            if (!_sender.TrySend(unsafe(new D3D12Texture(image.Resource))))
            {
                LogDropped(_sender.Name);
            }
        }
    }

    /// <inheritdoc/>
    public VideoRenderResult Render<TState>(
        VideoFormat format,
        scoped in TState state,
        VideoTargetRenderer<TState> render
    )
        where TState : allows ref struct
    {
        ArgumentNullException.ThrowIfNull(render);
        SpoutFormat shared = format.PixelFormat switch
        {
            PixelFormat.Bgra => SpoutFormat.Bgra8Unorm,
            PixelFormat.Rgba => SpoutFormat.Rgba8Unorm,
            _ => SpoutFormat.Unknown,
        };
        if (shared == SpoutFormat.Unknown)
        {
            return VideoRenderResult.Unavailable;
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (
                !_sender.TryBeginFrame(
                    format.CodedSize.Width,
                    format.CodedSize.Height,
                    shared,
                    out SpoutSenderFrame<D3D12Texture> frame
                )
            )
            {
                LogDropped(_sender.Name);
                return VideoRenderResult.Skipped;
            }

            using (frame)
            {
                // Spout's queue finishes before the texture is published, so drawing on another queue
                // makes it wait.
                VideoTarget target = new(
                    new VideoStorage(
                        // SAFETY: the texture is Spout's until the frame is disposed, and the queue the engine's.
                        unsafe(
                            new D3D12Image(
                                frame.Texture.NativePointer,
                                0,
                                _engine.Adapter,
                                new D3D12Sync(releaseQueue: _engine.Queue.Address)
                            )
                        )
                    ),
                    format
                );
                if (!render(in target, in state))
                {
                    return VideoRenderResult.Unavailable;
                }

                frame.Publish();
                return VideoRenderResult.Rendered;
            }
        }
    }

    /// <summary>Stops publishing and releases the sender.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _sender.Dispose();
            _device.Dispose();
            _engine.Dispose();
        }
    }

    [LoggerMessage(
        2310,
        LogLevel.Debug,
        "A receiver held Spout sender {Sender}'s texture too long; a frame was dropped."
    )]
    private partial void LogDropped(string sender);
}
