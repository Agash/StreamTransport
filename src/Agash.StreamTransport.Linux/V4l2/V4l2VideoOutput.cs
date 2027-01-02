using System.Globalization;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using static Agash.StreamTransport.Linux.Libc;
using static Agash.StreamTransport.Linux.V4l2.V4l2Native;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>
/// Writes frames to a webcam device, whole and in one format and size for as long as it is open: programs that read the
/// device settle on a format once, and the driver takes no other while they do. A first black picture makes the
/// device a camera before a frame has come, which is when call apps list a v4l2loopback device with exclusive capabilities.
/// </summary>
internal sealed partial class V4l2VideoOutput : IVideoOutput
{
    // What a viewer sees of a stream that changes its size with the network.
    private static readonly VideoSize _canvas = new(1920, 1080);

    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly IDisposable _written;
    private readonly int _fd;
    private readonly WebcamPicture _picture;
    private bool _disposed;

    public V4l2VideoOutput(string provider, string path, ILoggerFactory loggers)
    {
        Provider = provider;
        Name = path;
        _logger = loggers.CreateLogger<V4l2VideoOutput>();
        _fd = Open(path, ORdWr | OCloExec);
        if (_fd < 0)
        {
            throw Failure(path, "could not be opened", Marshal.GetLastPInvokeError());
        }

        try
        {
            _picture = Negotiate();
            _written = WrittenDevices.Add(path);
        }
        catch
        {
            _ = Close(_fd);
            throw;
        }

        Constraints = VideoConstraints.Cpu(_picture.Format) with { Canvas = _picture.Size };
        WritePicture();
    }

    public string Provider { get; }

    public string Name { get; }

    public VideoConstraints Constraints { get; }

    public void OnFrame(in VideoFrame frame)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _picture.Draw(in frame);
            WritePicture();
        }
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
            _ = Close(_fd);
            _written.Dispose();
        }
    }

    private static Exception Failure(string path, string what, int error)
    {
        string message = string.Create(CultureInfo.InvariantCulture, $"{path} {what} ({error}).");
        VideoOutputReason reason = V4l2OutputDevices.ReasonFor(error);
        return reason == VideoOutputReason.NoAnswer
            ? new IOException(message)
            : new VideoOutputUnavailableException(reason, message);
    }

    // The driver answers with the format it took: the one a program already reads the device in, when one does.
    private WebcamPicture Negotiate()
    {
        const PixelFormat Preferred = PixelFormat.Nv12;
        Format request = new() { Type = BufTypeVideoOutput };
        request.Pix.Width = (uint)_canvas.Width;
        request.Pix.Height = (uint)_canvas.Height;
        request.Pix.PixelFormat = V4l2Formats.Nv12;
        request.Pix.Field = FieldNone;
        request.Pix.BytesPerLine = (uint)PlaneLayout.Packed(Preferred, _canvas)[0].Stride;
        request.Pix.SizeImage = (uint)PlaneLayout.PackedSize(Preferred, _canvas);
        if (Control(_fd, SetFmt, ref request) < 0)
        {
            throw Failure(Name, "took no format", Marshal.GetLastPInvokeError());
        }

        VideoSize size = new((int)request.Pix.Width, (int)request.Pix.Height);
        if (
            V4l2Formats.ToMedia(request.Pix.PixelFormat) is not { } format
            || size.Width <= 0
            || size.Height <= 0
            || size.Width % 2 != 0
            || size.Height % 2 != 0
        )
        {
            throw new IOException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{Name} is held in {FourCcName(request.Pix.PixelFormat)} at {size.Width}x{size.Height}, which cannot be written."
                )
            );
        }

        LogFormat(
            Name,
            format,
            string.Create(CultureInfo.InvariantCulture, $"{size.Width}x{size.Height}")
        );
        return new WebcamPicture(format, size);
    }

    private void WritePicture()
    {
        ReadOnlySpan<byte> pixels = _picture.Pixels;
        fixed (byte* data = pixels)
        {
            // SAFETY: the picture is pinned and written whole.
            if (unsafe(Write(_fd, data, (nuint)pixels.Length)) < 0)
            {
                LogWriteFailed(Name, Marshal.GetLastPInvokeError());
            }
        }
    }

    [LoggerMessage(2570, LogLevel.Information, "Writing {Device} as {Format} {Size}.")]
    private partial void LogFormat(string device, PixelFormat format, string size);

    [LoggerMessage(2571, LogLevel.Warning, "A frame could not be written to {Device} ({Errno}).")]
    private partial void LogWriteFailed(string device, int errno);
}
