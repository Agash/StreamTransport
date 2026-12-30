using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using AVFoundation;
using CoreFoundation;
using CoreMedia;
using CoreVideo;
using Foundation;
using Microsoft.Extensions.Logging;
using ObjCRuntime;

namespace Agash.StreamTransport.MacOS.AVFoundation;

/// <summary>
/// An open camera: a capture session that runs while a consumer is connected, whose video output calls back on a queue
/// of its own.
/// </summary>
internal sealed partial class AVFoundationVideoInput : IVideoInput, IVideoFrameRetainer
{
    private readonly ILogger _logger;
    private readonly AVCaptureSession _session = new();
    private readonly AVCaptureVideoDataOutput _output = new();
    private readonly DispatchQueue _frames;
    private readonly SampleDelegate _delegate;
    private readonly ImmutableArray<NSObject> _observers;

    private readonly VideoConsumers _consumers;
    private CVPixelBuffer? _delivering;

    /// <summary>Opens a camera.</summary>
    /// <param name="info">The camera.</param>
    /// <param name="mode">The mode it captures in.</param>
    /// <param name="device">Its device.</param>
    /// <param name="loggers">Where it logs.</param>
    public AVFoundationVideoInput(
        VideoInputInfo info,
        VideoInputMode mode,
        AVCaptureDevice device,
        ILoggerFactory loggers
    )
    {
        Info = info;
        Mode = mode;
        _logger = loggers.CreateLogger<AVFoundationVideoInput>();
        _frames = new DispatchQueue($"StreamTransport camera {info.Name}");
        _delegate = new SampleDelegate(this);
        _consumers = new VideoConsumers(Run, LogConsumerFailed, Close);
        try
        {
            Configure(device, mode);
        }
        catch
        {
            Close();
            throw;
        }

        _observers =
        [
            AVCaptureSession.Notifications.ObserveRuntimeError(_session, (_, failure) =>
                LogFailed(info.Name, failure.Error?.LocalizedDescription)
            ),
            AVCaptureDevice.Notifications.ObserveWasDisconnected(device, (_, _) =>
                LogGone(info.Name)
            ),
        ];
        LogOpened(info.Name, mode);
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
    VideoFrameLease IVideoFrameRetainer.Retain(in VideoFrame frame) =>
        new PixelBufferFrameLease(
            in frame,
            _delivering
                ?? throw new InvalidOperationException("Frames are kept while they are delivered.")
        );

    private void Configure(AVCaptureDevice device, VideoInputMode mode)
    {
        AVCaptureDeviceFormat format = AVFoundationFormats.Find(device, mode)
            ?? throw new NotSupportedException($"{Info.Name} no longer offers {mode}.");
        AVCaptureDeviceInput input = AVCaptureDeviceInput.FromDevice(device, out NSError? error)
            ?? throw new InvalidOperationException(
                $"{Info.Name} could not be opened: {error?.LocalizedDescription}"
            );
        _session.BeginConfiguration();
        if (!_session.CanAddInput(input) || !_session.CanAddOutput(_output))
        {
            throw new InvalidOperationException($"{Info.Name} cannot be captured now.");
        }

        _session.AddInput(input);
        _output.AlwaysDiscardsLateVideoFrames = true;
        _output.WeakVideoSettings = new CVPixelBufferAttributes
        {
            PixelFormatType = (CVPixelFormatType)
                ((CMVideoFormatDescription)format.FormatDescription!).MediaSubType,
        }.Dictionary;
        _output.SetSampleBufferDelegate(_delegate, _frames);
        _session.AddOutput(_output);
        if (device.LockForConfiguration(out error))
        {
            try
            {
                device.ActiveFormat = format;
                if (
                    mode.FrameRate is { } rate
                    && AVFoundationFormats.FrameDuration(format, rate) is { } frame
                )
                {
                    device.ActiveVideoMinFrameDuration = frame;
                    device.ActiveVideoMaxFrameDuration = frame;
                }
            }
            catch (ObjCException exception)
            {
                // A rate the format refuses leaves the device at its own.
                LogRateKept(exception, Info.Name, mode.FrameRate);
            }
            finally
            {
                device.UnlockForConfiguration();
            }
        }
        else
        {
            LogModeKept(Info.Name, mode, error?.LocalizedDescription);
        }

        _session.CommitConfiguration();
    }

    private void Run(ImmutableArray<VideoConstraints> connected)
    {
        if (connected.IsEmpty)
        {
            _session.StopRunning();
        }
        else if (!_session.Running)
        {
            _session.StartRunning();
        }
    }

    private void Close()
    {
        if (!_observers.IsDefault)
        {
            foreach (NSObject observer in _observers)
            {
                observer.Dispose();
            }
        }

        _session.StopRunning();
        _output.SetSampleBufferDelegate(null, null);
        _session.Dispose();
        _output.Dispose();
        _delegate.Dispose();
    }

    // On the frame queue; the buffer is the camera's while the call lasts.
    private void Deliver(CMSampleBuffer sample)
    {
        using var buffer = sample.GetImageBuffer() as CVPixelBuffer;
        if (buffer is null || AVFoundationFormats.ToMedia(buffer.PixelFormatType) is not { } pixels)
        {
            return;
        }

        Captured captured = new(
            buffer,
            buffer.GetIOSurface()?.Handle ?? 0,
            new VideoFormat(pixels, (int)buffer.Width, (int)buffer.Height),
            Timestamp(sample.PresentationTimeStamp),
            AVFoundationFormats.Color(buffer)
        );
        _delivering = buffer;
        try
        {
            _consumers.Deliver(
                (Input: this, Captured: captured),
                static (in delivery, consumer, constraints) =>
                    delivery.Input.Deliver(consumer, constraints, delivery.Captured)
            );
        }
        finally
        {
            _delivering = null;
        }
    }

    // A frame in the storage the consumer takes: the camera's surface itself on its GPU, or mapped.
    private void Deliver(
        IVideoFrameConsumer consumer,
        VideoConstraints constraints,
        in Captured captured
    )
    {
        if (
            captured.Surface != 0
            && constraints.Storages.Contains(VideoStorageKind.IOSurface)
            && constraints.Device is { } device
        )
        {
            VideoFrame shared = new(
                // SAFETY: the buffer holds its surface while it is delivered, and each frame kept holds the buffer.
                new VideoStorage(unsafe(new IOSurfaceImage(captured.Surface, device))),
                captured.Format,
                captured.Timestamp,
                color: captured.Color,
                retainer: this
            );
            consumer.OnFrame(in shared);
            return;
        }

        PixelBufferFrameLease.Lock(captured.Buffer);
        try
        {
            VideoFrame mapped = Mapped(
                captured.Buffer,
                captured.Format,
                captured.Timestamp,
                captured.Color
            );
            consumer.OnFrame(in mapped);
        }
        finally
        {
            _ = captured.Buffer.Unlock(CVPixelBufferLock.ReadOnly);
        }
    }

    private VideoFrame Mapped(
        CVPixelBuffer buffer,
        VideoFormat format,
        MediaTimestamp timestamp,
        VideoColor color
    ) =>
        buffer.IsPlanar
            ? VideoFrame.FromPlanes(
                format,
                timestamp,
                PixelBufferFrameLease.PlaneOf(buffer, 0),
                (int)buffer.GetBytesPerRowOfPlane(0),
                PixelBufferFrameLease.PlaneOf(buffer, 1),
                (int)buffer.GetBytesPerRowOfPlane(1),
                color: color,
                retainer: this
            )
            : VideoFrame.FromPlanes(
                format,
                timestamp,
                PixelBufferFrameLease.PlaneOf(buffer, 0),
                (int)buffer.BytesPerRow,
                color: color,
                retainer: this
            );

    // Frames are stamped on the session's clock, which a device may bring itself; the host's clock is the media clock.
    private MediaTimestamp Timestamp(CMTime time)
    {
        MediaTime now = MediaClock.System.Now;
        if (!time.IsNumeric)
        {
            return MediaTimestamp.Observed(now);
        }

        using CMClock? clock = _session.SynchronizationClock;
        CMTime host = clock is null
            ? time
            : CMClockOrTimebase.ConvertTime(time, clock, CMClock.HostTimeClock);
        MediaTime captured = new((long)(host.Seconds * 1_000_000_000));
        return (now - captured).Duration() < TimeSpan.FromSeconds(2)
            ? MediaTimestamp.Captured(captured)
            : MediaTimestamp.Observed(now);
    }

    [LoggerMessage(2430, LogLevel.Information, "Opened {Camera} in {Mode}.")]
    private partial void LogOpened(string camera, VideoInputMode mode);

    [LoggerMessage(2431, LogLevel.Warning, "A consumer failed to take a camera frame.")]
    private partial void LogConsumerFailed(Exception exception);

    [LoggerMessage(2432, LogLevel.Warning, "{Camera} keeps its own frame rate instead of {Rate}.")]
    private partial void LogRateKept(Exception exception, string camera, double? rate);

    [LoggerMessage(2433, LogLevel.Warning, "{Camera} could not be set to {Mode}: {Reason}")]
    private partial void LogModeKept(string camera, VideoInputMode mode, string? reason);

    [LoggerMessage(2434, LogLevel.Error, "The capture from {Camera} failed: {Reason}")]
    private partial void LogFailed(string camera, string? reason);

    [LoggerMessage(2435, LogLevel.Error, "{Camera} was disconnected.")]
    private partial void LogGone(string camera);

    // A buffer the camera handed over, and what its frames say of it.
    private readonly record struct Captured(
        CVPixelBuffer Buffer,
        nint Surface,
        VideoFormat Format,
        MediaTimestamp Timestamp,
        VideoColor Color
    );

    private sealed class SampleDelegate(AVFoundationVideoInput input)
        : AVCaptureVideoDataOutputSampleBufferDelegate
    {
        public override void DidOutputSampleBuffer(
            AVCaptureOutput captureOutput,
            CMSampleBuffer sampleBuffer,
            AVCaptureConnection connection
        )
        {
            // The capture pool stalls unless each sample is let go of at once.
            using (sampleBuffer)
            {
                input.Deliver(sampleBuffer);
            }
        }
    }
}
