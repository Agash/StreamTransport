using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Direct3D12;
using Agash.StreamTransport.Windows.Native;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spout2.NET;

namespace Agash.StreamTransport.Windows.Spout;

/// <summary>
/// Frames of a Spout sender as Direct3D 12 textures, zero-copy while a consumer's call lasts; a consumer
/// that keeps a frame gets a copy made on the GPU. Spout carries no capture time, so frames are stamped
/// with when they were observed. One receiver serves every connected consumer and runs while any is
/// connected.
/// </summary>
public sealed partial class SpoutVideoSource : IVideoSource, IDisposable
{
    private readonly SpoutVideoSourceOptions _options;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _logger;
    private readonly VideoConsumers _consumers;
    private Receiving? _receiving;

    /// <summary>Initializes a new instance of the <see cref="SpoutVideoSource"/> class: a source of a Spout sender's frames.</summary>
    /// <param name="options">What to receive; defaults when null.</param>
    /// <param name="loggerFactory">Where the source and Spout log.</param>
    public SpoutVideoSource(
        SpoutVideoSourceOptions? options = null,
        ILoggerFactory? loggerFactory = null
    )
    {
        _options = options ?? new SpoutVideoSourceOptions();
        _loggers = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggers.CreateLogger<SpoutVideoSource>();
        _consumers = new VideoConsumers(Run, LogConsumerFailed);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Frames are the sender's own: 8-bit BGRA or RGBA textures on the sender's GPU. What a consumer needs
    /// beyond that, a processor makes.
    /// </remarks>
    public IDisposable Connect(IVideoFrameConsumer consumer, VideoConstraints constraints) =>
        _consumers.Connect(consumer, constraints);

    /// <summary>Stops receiving and disconnects every consumer.</summary>
    public void Dispose() => _consumers.Dispose();

    private void Run(ImmutableArray<VideoConstraints> connected)
    {
        // One that ended with an error is made again for the next consumer.
        if (_receiving is { } running && (connected.IsEmpty || running.HasEnded))
        {
            _receiving = null;
            running.Dispose();
        }

        if (!connected.IsEmpty)
        {
            _receiving ??= new Receiving(this);
        }
    }

    [LoggerMessage(2300, LogLevel.Information, "Receiving Spout on {Adapter}.")]
    private partial void LogReceiving(GpuIdentity adapter);

    [LoggerMessage(
        2301,
        LogLevel.Warning,
        "Spout sender {Sender} sends {Format}, which is not 8-bit RGB; its frames are skipped."
    )]
    private partial void LogUnsupportedFormat(string sender, SpoutFormat format);

    [LoggerMessage(2302, LogLevel.Error, "Receiving Spout stopped with an error.")]
    private partial void LogReceiveFailed(Exception exception);

    [LoggerMessage(2303, LogLevel.Warning, "A consumer failed to take a Spout frame.")]
    private partial void LogConsumerFailed(Exception exception);

    // One Spout receiver on a Direct3D 12 device of the source's, handing frames to the consumers.
    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "The loop releases them as it ends, so nothing is released while it may still use them."
    )]
    private sealed class Receiving : IVideoFrameRetainer, IDisposable
    {
        private readonly SpoutVideoSource _source;
        private readonly D3D12Engine _engine;
        private readonly SpoutD3D12Device _device;
        private readonly SpoutReceiver<D3D12Texture> _receiver;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _running;
        private D3D12TexturePool? _copies;
        private SpoutFormat _refused;

        public Receiving(SpoutVideoSource source)
        {
            _source = source;
            // A direct queue: Spout copies on it, and waits for what is submitted to it before it lets the
            // sender reuse its texture.
            using ComPtr<ID3D12Device> device = D3D12Devices.Create(source._options.Adapter);
            _engine = new D3D12Engine(device, direct: true);
            try
            {
                // SAFETY: the engine's device and queue live until Release, after Spout has let go of them.
                _device =
                    unsafe(
                    SpoutD3D12Device.FromDevice(
                        _engine.Device.Address,
                        _engine.Queue.Address,
                        new SpoutDeviceOptions { LoggerFactory = source._loggers }
                    )
                );
                _receiver = _device.CreateReceiver(
                    new SpoutReceiverOptions
                    {
                        SenderName = source._options.SenderName,
                        WaitForFrameSync = source._options.WaitForFrameSync,
                    }
                );
            }
            catch
            {
                _device?.Dispose();
                _engine.Dispose();
                throw;
            }

            source.LogReceiving(_engine.Adapter);
            _running = RunAsync();
        }

        public bool HasEnded => _running.IsCompleted;

        // Stops receiving without waiting for it: the loop releases the receiver and the devices itself as it
        // ends, so nothing is released while it may still be using them and nobody blocks on it.
        public void Dispose()
        {
            if (!HasEnded)
            {
                _stop.Cancel();
            }
        }

        // A kept frame is copied, on Spout's queue, into a texture of the source's: Spout waits for that
        // queue before the sender may write its texture again, so the copy reads the frame as delivered.
        public VideoFrameLease Retain(in VideoFrame frame)
        {
            _ = frame.Storage.TryGetValue(out D3D12Image image);
            ComPtr<ID3D12Resource> source = D3D12Engine.TextureOf(image);
            DXGI_FORMAT format = Unorm(D3D12Memory.Describe(source).Format);
            VideoSize size = new(frame.Format.VisibleRect.Width, frame.Format.VisibleRect.Height);
            if (_copies?.Fits(format, size) != true)
            {
                _copies?.Dispose();
                _copies = new D3D12TexturePool(
                    _engine,
                    format,
                    size.Width,
                    size.Height,
                    shaderWritten: false
                );
            }

            PooledTexture copy = _copies.Rent();
            D3D12Recording commands = _engine.Begin();
            commands.Transition(
                copy.Texture,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST
            );
            commands.Copy(copy.Texture, 0, source, 0);
            commands.Transition(
                copy.Texture,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON
            );
            VideoFrame kept = new(
                new VideoStorage(_engine.ImageOf(copy.Texture, _engine.Submit())),
                frame.Format,
                frame.Timestamp,
                color: frame.Color,
                orientation: frame.Orientation,
                duration: frame.Duration
            );
            return D3D12FrameLease.Of(in kept, copy);
        }

        private static PixelFormat? PixelFormatOf(SpoutFormat format) =>
            format switch
            {
                SpoutFormat.Bgra8Unorm or SpoutFormat.Bgra8UnormSrgb or SpoutFormat.Bgrx8Unorm =>
                    PixelFormat.Bgra,
                SpoutFormat.Rgba8Unorm or SpoutFormat.Rgba8UnormSrgb => PixelFormat.Rgba,
                _ => null,
            };

        // Copies keep the sender's bytes in a UNORM texture of the same family, so shaders read the
        // encoded values as they are.
        private static DXGI_FORMAT Unorm(DXGI_FORMAT format) =>
            format switch
            {
                DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM_SRGB =>
                    DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM_SRGB =>
                    DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
                DXGI_FORMAT.DXGI_FORMAT_B8G8R8X8_UNORM_SRGB =>
                    DXGI_FORMAT.DXGI_FORMAT_B8G8R8X8_UNORM,
                _ => format,
            };

        private void Release()
        {
            _receiver.Dispose();
            _device.Dispose();
            _copies?.Dispose();
            _engine.Dispose();
            _stop.Dispose();
        }

        private async Task RunAsync()
        {
            try
            {
                await _receiver.RunAsync(Deliver, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Deliberately not logged: cancellation is how receiving stops.
            }
            catch (Exception failure) when (failure is not OutOfMemoryException)
            {
                _source.LogReceiveFailed(failure);
            }
            finally
            {
                Release();
            }
        }

        private void Deliver(in SpoutFrame<D3D12Texture> frame)
        {
            if (!frame.IsNew)
            {
                return;
            }

            if (PixelFormatOf(frame.Format) is not { } pixelFormat)
            {
                if (_refused != frame.Format)
                {
                    _refused = frame.Format;
                    _source.LogUnsupportedFormat(frame.Sender.Name, frame.Format);
                }

                return;
            }

            // Spout finishes its queue before the sender may write the texture again, so a reader that
            // makes that queue wait for its reads reads the texture in place.
            VideoFrame video = new(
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
                new VideoFormat(pixelFormat, frame.Width, frame.Height),
                MediaTimestamp.Observed(MediaTime.Zero + frame.ObservedAt),
                color: VideoColor.Srgb,
                retainer: this
            );
            _source._consumers.Deliver(in video);
        }
    }
}
