using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>
/// An open V4L2 capture node. It streams while a consumer is connected; each frame is a driver buffer, handed to
/// every consumer in the storage it takes and given back once the last of them lets go. A consumer that keeps a
/// frame keeps its buffer, so one that keeps many for long starves the capture.
/// </summary>
internal sealed partial class V4l2VideoInput : IVideoInput, IVideoFrameRetainer
{
    private readonly ILogger _logger;
    private readonly V4l2Device _device;
    private readonly WakeEvent _wake;

    private readonly VideoConsumers _consumers;
    private Thread? _thread;
    private volatile bool _failed;
    private CaptureBuffer? _delivering;

    /// <summary>Initializes a new instance of the <see cref="V4l2VideoInput"/> class: opens a node.</summary>
    /// <param name="info">The node.</param>
    /// <param name="mode">The mode it captures in.</param>
    /// <param name="loggers">Where it logs.</param>
    public V4l2VideoInput(VideoInputInfo info, VideoInputMode mode, ILoggerFactory loggers)
    {
        Info = info;
        _logger = loggers.CreateLogger<V4l2VideoInput>();
        _wake = new WakeEvent();
        try
        {
            _device = new V4l2Device(info.Id, info.Name, mode);
        }
        catch
        {
            _wake.Dispose();
            throw;
        }

        _consumers = new VideoConsumers(Run, LogConsumerFailed, Close);
        V4l2CaptureFormat format = _device.Format;
        Mode = mode with { Size = format.Picture.CodedSize };
        LogOpened(info.Name, Mode, V4l2Native.FourCcName(format.FourCc), format.Imports);
        if (_device.KeepsOwnRate)
        {
            LogRateKept(info.Name, mode.FrameRate);
        }
    }

    /// <inheritdoc/>
    public VideoInputInfo Info { get; }

    /// <inheritdoc/>
    public VideoInputMode? Mode { get; }

    /// <inheritdoc/>
    public IDisposable Connect(IVideoFrameConsumer consumer, VideoConstraints constraints) =>
        _consumers.Connect(consumer, constraints);

    /// <inheritdoc/>
    public void Dispose() => _consumers.Dispose();

    /// <inheritdoc/>
    VideoFrameLease IVideoFrameRetainer.Retain(in VideoFrame frame)
    {
        CaptureBuffer buffer = _delivering
            ?? throw new InvalidOperationException("Frames are kept while they are delivered.");
        buffer.Hold();
        return new V4l2FrameLease(buffer, in frame);
    }

    private void Run(ImmutableArray<VideoConstraints> connected)
    {
        // A capture that failed is started again for the next consumer.
        if (_thread is { } running && (connected.IsEmpty || _failed))
        {
            _wake.Set();
            running.Join();
            _thread = null;
            _wake.Reset();
            _device.Stop();
        }

        if (!connected.IsEmpty && _thread is null)
        {
            _failed = false;
            _device.Start();
            _thread = new Thread(Capture) { IsBackground = true, Name = $"V4L2 {Info.Name}" };
            _thread.Start();
        }
    }

    private void Close()
    {
        _device.Dispose();
        _wake.Dispose();
    }

    private void Capture()
    {
        try
        {
            while (!_wake.Wait(_device.Fd))
            {
                if (_device.Take(out MediaTimestamp timestamp, out bool damaged) is not { } buffer)
                {
                    continue;
                }

                try
                {
                    if (!damaged)
                    {
                        Deliver(buffer, timestamp);
                    }
                }
                finally
                {
                    buffer.Release();
                }
            }
        }
        catch (IOException exception)
        {
            _failed = true;
            LogFailed(Info.Name, exception);
        }
    }

    private void Deliver(CaptureBuffer buffer, MediaTimestamp timestamp)
    {
        _delivering = buffer;
        try
        {
            _consumers.Deliver(
                (Input: this, Buffer: buffer, Timestamp: timestamp),
                static (in captured, consumer, constraints) =>
                    captured.Input.Deliver(
                        consumer,
                        constraints,
                        captured.Buffer,
                        captured.Timestamp
                    )
            );
        }
        finally
        {
            _delivering = null;
        }
    }

    // A frame in the storage the consumer takes: the driver's memory itself on its GPU, or mapped.
    private void Deliver(
        IVideoFrameConsumer consumer,
        VideoConstraints constraints,
        CaptureBuffer buffer,
        MediaTimestamp timestamp
    )
    {
        V4l2CaptureFormat format = _device.Format;
        if (
            buffer.Imports
            && constraints.Storages.Contains(VideoStorageKind.DmaBuf)
            && constraints.Device is { Kind: GpuIdentityKind.DrmDevice } device
        )
        {
            VideoFrame shared = new(
                new VideoStorage(buffer.Share(device)),
                format.Picture,
                timestamp,
                color: format.Color,
                retainer: this
            );
            consumer.OnFrame(in shared);
            return;
        }

        ImmutableArray<CapturePlane> planes = format.Planes;
        var mapped = VideoFrame.FromPlanes(
            format.Picture,
            timestamp,
            buffer.GetPlane(0),
            planes[0].Stride,
            planes.Length > 1 ? buffer.GetPlane(1) : default,
            planes.Length > 1 ? planes[1].Stride : 0,
            planes.Length > 2 ? buffer.GetPlane(2) : default,
            planes.Length > 2 ? planes[2].Stride : 0,
            color: format.Color,
            retainer: this
        );
        consumer.OnFrame(in mapped);
    }

    [LoggerMessage(
        2565,
        LogLevel.Information,
        "Opened {Device} in {Mode} ({FourCc}); its buffers suit GPUs: {Imports}."
    )]
    private partial void LogOpened(
        string device,
        VideoInputMode? mode,
        string fourCc,
        bool imports
    );

    [LoggerMessage(2566, LogLevel.Error, "The capture from {Device} failed and stops.")]
    private partial void LogFailed(string device, Exception exception);

    [LoggerMessage(2567, LogLevel.Warning, "A consumer failed to take a V4L2 frame.")]
    private partial void LogConsumerFailed(Exception exception);

    [LoggerMessage(
        2568,
        LogLevel.Information,
        "{Device} keeps its own frame rate instead of {Rate}."
    )]
    private partial void LogRateKept(string device, double? rate);
}
