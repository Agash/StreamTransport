using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// An open camera: packets are read and decoded on a thread of its own while a consumer is connected. A device that
/// sends nothing may hold a read for good (DirectShow's does not look at FFmpeg's interrupt), so nothing waits for the
/// thread: it is asked to stop, goes on when a consumer connects before it has, and lets the camera go as it ends.
/// </summary>
internal sealed partial class FFmpegVideoInput : IVideoInput, IVideoFrameRetainer
{
    private static readonly TimeSpan _plausibleSkew = TimeSpan.FromSeconds(2);

    private readonly ILogger _logger;
    private readonly VideoConsumers _consumers;

    // Guards the thread and what is asked of it.
    private readonly Lock _gate = new();
    private readonly FF.MediaReader _reader;
    private readonly FF.MediaStream _stream;
    private readonly FF.Decoder _decoder;
    private readonly FF.Frame _converted = new();
    private readonly FF.Packet _packet = new();
    private FF.Scaler? _scaler;
    private CancellationTokenSource _stop = new();
    private Thread? _thread;
    private FF.Frame? _delivering;
    private bool _wanted;
    private bool _closed;

    public FFmpegVideoInput(VideoInputInfo info, FF.MediaReader reader, ILoggerFactory loggers)
    {
        Info = info;
        _reader = reader;
        _logger = loggers.CreateLogger<FFmpegVideoInput>();
        _stream = reader.FindBestStream(FF.MediaType.Video)
            ?? throw new InvalidOperationException($"{info.Name} has no video stream.");
        _decoder = _stream.CreateDecoder(
            options: new FF.DecoderOptions { LowDelay = true, PacketTimeBase = _stream.TimeBase }
        );
        FF.Rational rate = _stream.FrameRate;
        Mode = new VideoInputMode(
            PixelFormat.Nv12,
            new VideoSize(_stream.Width, _stream.Height),
            rate.Numerator > 0 && rate.Denominator > 0
                ? Math.Round((double)rate.Numerator / rate.Denominator, 3, MidpointRounding.ToEven)
                : null
        );
        _consumers = new VideoConsumers(Run, LogConsumerFailed, Close);
        LogOpened(info.Name, _stream.CodecId.ToString(), Mode.Value);
    }

    public VideoInputInfo Info { get; }

    public VideoInputMode? Mode { get; }

    public IDisposable Connect(IVideoFrameConsumer consumer, VideoConstraints constraints) =>
        _consumers.Connect(consumer, constraints);

    public void Dispose() => _consumers.Dispose();

    // Called inside OnFrame, on the reading thread: a kept frame is another reference to the decoder's picture.
    VideoFrameLease IVideoFrameRetainer.Retain(in VideoFrame frame) =>
        FFmpegFrameLease.Of(
            in frame,
            _delivering
                ?? throw new InvalidOperationException("Frames are kept while they are delivered.")
        );

    private void Run(ImmutableArray<VideoConstraints> connected)
    {
        lock (_gate)
        {
            _wanted = !connected.IsEmpty;
            if (!_wanted)
            {
                _stop.Cancel();
                return;
            }

            if (_stop.IsCancellationRequested)
            {
                _stop.Dispose();
                _stop = new CancellationTokenSource();
            }

            if (_thread is null)
            {
                _thread = new Thread(Read)
                {
                    IsBackground = true,
                    Name = $"FFmpeg capture {Info.Name}",
                };
                _thread.Start();
            }
        }
    }

    private void Close()
    {
        lock (_gate)
        {
            _closed = true;
            if (_thread is null)
            {
                Release();
            }
        }
    }

    private void Release()
    {
        _decoder.Dispose();
        _reader.Dispose();
        _converted.Dispose();
        _packet.Dispose();
        _scaler?.Dispose();
        _stop.Dispose();
    }

    // What the next read may be stopped by; null when the thread is to end, which it then is to everyone else.
    private CancellationToken? NextRead()
    {
        lock (_gate)
        {
            if (_wanted)
            {
                return _stop.Token;
            }

            Ended();
            return null;
        }
    }

    // On the thread as it ends, holding the lock.
    private void Ended()
    {
        if (_thread == Thread.CurrentThread)
        {
            _thread = null;
            if (_closed)
            {
                Release();
            }
        }
    }

    private void Read()
    {
        try
        {
            while (NextRead() is { } stop && TryRead(stop))
            {
                if (_packet.StreamIndex != _stream.Index)
                {
                    continue;
                }

                MediaTimestamp timestamp = Timestamp(_packet.PresentationTimestamp);
                foreach (FF.Frame frame in _decoder.Decode(_packet))
                {
                    Deliver(frame, timestamp);
                }
            }
        }
        catch (FF.FFmpegException exception)
        {
            LogReadFailed(exception, Info.Name);
        }
        finally
        {
            lock (_gate)
            {
                Ended();
            }
        }
    }

    // False at the end of the stream. A read that was stopped leaves no packet.
    private bool TryRead(CancellationToken stop)
    {
        try
        {
            return _reader.TryReadPacket(_packet, stop);
        }
        catch (OperationCanceledException)
        {
            // Deliberately not logged: it is how a read is stopped; whether to go on is asked next.
            _packet.StreamIndex = -1;
            return true;
        }
    }

    private void Deliver(FF.Frame decoded, MediaTimestamp timestamp)
    {
        FF.Frame source = decoded;
        PixelFormat? format = Formats.FromFFmpeg(decoded.PixelFormat);
        if (format is null)
        {
            // MJPEG decodes to full-range planar 4:2:x, which the model does not carry: made NV12.
            _scaler ??= new FF.Scaler();
            _converted.Reset();
            _converted.Width = decoded.Width;
            _converted.Height = decoded.Height;
            _converted.PixelFormat = FF.PixelFormat.Nv12;
            _scaler.Scale(decoded, _converted);
            _converted.CopyPropertiesFrom(decoded);
            source = _converted;
            format = PixelFormat.Nv12;
        }

        VideoColor color = new(
            ColorMatrix.Bt601,
            source.ColorRange == FF.ColorRange.Full ? ColorRange.Full : ColorRange.Limited,
            ColorPrimaries.Bt709,
            TransferFunction.Bt709
        );
        VideoFrame frame = FFmpegFrames.View(
            source,
            new VideoFormat(format.Value, source.Width, source.Height),
            timestamp,
            color,
            retainer: this
        );
        _delivering = source;
        try
        {
            _consumers.Deliver(in frame);
        }
        finally
        {
            _delivering = null;
        }
    }

    // A packet time on the media clock (v4l2's monotonic stamps) is the capture time; others are not.
    private MediaTimestamp Timestamp(long? pts)
    {
        MediaTime now = MediaClock.System.Now;
        if (pts is not { } value)
        {
            return MediaTimestamp.Observed(now);
        }

        FF.Rational timeBase = _stream.TimeBase;
        var captured = new MediaTime(
            (long)((Int128)value * timeBase.Numerator * 1_000_000_000 / timeBase.Denominator)
        );
        return (now - captured).Duration() < _plausibleSkew
            ? MediaTimestamp.Captured(captured)
            : MediaTimestamp.Observed(now);
    }

    [LoggerMessage(1030, LogLevel.Information, "Opened {Camera} through FFmpeg: {Codec}, {Mode}.")]
    private partial void LogOpened(string camera, string codec, VideoInputMode mode);

    [LoggerMessage(
        1031,
        LogLevel.Error,
        "Reading {Camera} through FFmpeg failed; its capture stops."
    )]
    private partial void LogReadFailed(Exception exception, string camera);

    [LoggerMessage(1032, LogLevel.Warning, "A consumer failed to take a captured frame.")]
    private partial void LogConsumerFailed(Exception exception);
}
