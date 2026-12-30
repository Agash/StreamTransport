using System.Globalization;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using static Agash.StreamTransport.Linux.Libc;
using static Agash.StreamTransport.Linux.V4l2.V4l2Native;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>
/// Writes each frame whole: the device is set to the first frame's format and size, and set again when they change.
/// </summary>
internal sealed partial class V4l2VideoOutput : IVideoOutput
{
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly int _fd;
    private VideoFormat? _format;
    private byte[] _picture = [];
    private bool _disposed;

    public V4l2VideoOutput(string provider, string path, ILoggerFactory loggers)
    {
        Provider = provider;
        Name = path;
        _logger = loggers.CreateLogger<V4l2VideoOutput>();
        _fd = Open(path, ORdWr | OCloExec);
        if (_fd < 0)
        {
            throw new IOException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{path} could not be opened ({Marshal.GetLastPInvokeError()})."
                )
            );
        }
    }

    public string Provider { get; }

    public string Name { get; }

    public VideoConstraints Constraints { get; } =
        VideoConstraints.Cpu(PixelFormat.Nv12, PixelFormat.Yuy2, PixelFormat.I420);

    public void OnFrame(in VideoFrame frame)
    {
        if (frame.Storage.Kind != VideoStorageKind.Cpu)
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (frame.Format != _format)
            {
                SetFormat(frame.Format);
            }

            // The visible picture packed, as the device was told.
            frame.CopyVisibleTo(
                _picture,
                PlaneLayout.Packed(frame.Format.PixelFormat, Visible(frame.Format))
            );
            fixed (byte* data = _picture)
            {
                // SAFETY: the picture is pinned and written whole.
                if (unsafe(Write(_fd, data, (nuint)_picture.Length)) < 0)
                {
                    LogWriteFailed(
                        Name,
                        Marshal.GetLastPInvokeError(),
                        frame.Format.VisibleRect.Width
                    );
                }
            }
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
        }
    }

    private static VideoSize Visible(VideoFormat format) =>
        new(format.VisibleRect.Width, format.VisibleRect.Height);

    private void SetFormat(VideoFormat format)
    {
        VideoSize size = Visible(format);
        int bytes = PlaneLayout.PackedSize(format.PixelFormat, size);
        Format request = new() { Type = BufTypeVideoOutput };
        request.Pix.Width = (uint)size.Width;
        request.Pix.Height = (uint)size.Height;
        request.Pix.PixelFormat = V4l2Formats.FromMedia(format.PixelFormat)[0];
        request.Pix.Field = FieldNone;
        request.Pix.BytesPerLine = (uint)PlaneLayout.Packed(format.PixelFormat, size)[0].Stride;
        request.Pix.SizeImage = (uint)bytes;
        string described = string.Create(
            CultureInfo.InvariantCulture,
            $"{size.Width}x{size.Height}"
        );
        if (Control(_fd, SetFmt, ref request) < 0)
        {
            throw new IOException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{Name} did not take {format.PixelFormat} at {described} ({Marshal.GetLastPInvokeError()})."
                )
            );
        }

        _picture = new byte[bytes];
        _format = format;
        LogFormat(Name, format.PixelFormat, described);
    }

    [LoggerMessage(2570, LogLevel.Information, "Writing {Device} as {Format} {Size}.")]
    private partial void LogFormat(string device, PixelFormat format, string size);

    [LoggerMessage(
        2571,
        LogLevel.Warning,
        "A frame could not be written to {Device} ({Errno}, width {Width})."
    )]
    private partial void LogWriteFailed(string device, int errno, int width);
}
