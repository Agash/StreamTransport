using System.Collections.Immutable;
using System.Runtime.Versioning;
using Agash.StreamTransport.Media;
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.D3D11VAExtensions;
using static FFmpeg.Interop.D3D12VAExtensions;
using static FFmpeg.Interop.DrmExtensions;
using static FFmpeg.Interop.HardwareFrameExtensions;
using static FFmpeg.Interop.VideoToolboxExtensions;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

// An IOSurface wrapped as a VideoToolbox frame without a copy.
[SupportedOSPlatform("macos")]
internal sealed class IOSurfaceInput : EncoderInput
{
    private readonly FF.HardwareDevice _device;
    private readonly FF.HardwareFramePool _pool;

    // Takes ownership of the device.
    public IOSurfaceInput(FF.HardwareDevice device, PixelFormat format, VideoSize size)
    {
        _device = device;
        _pool = FF.HardwareFramePool.Create(
            device,
            FF.PixelFormat.VideoToolbox,
            Formats.ToFFmpeg(format),
            size.Width,
            size.Height
        );
    }

    public override FF.PixelFormat ContextFormat => FF.PixelFormat.VideoToolbox;

    public override FF.HardwareFramePool Pool => _pool;

    public override void Prepare(in VideoFrame frame, long pts, FF.Frame destination)
    {
        if (!frame.Storage.TryGetValue(out IOSurfaceImage image))
        {
            throw new ArgumentException("The frame is not an IOSurface.", nameof(frame));
        }

        if (image.SharedEvent != 0)
        {
            throw new NotSupportedException(
                "IOSurface frames synchronised by a shared event are not supported yet; deliver them finished."
            );
        }

        // SAFETY: the surface of a borrowed frame is alive, and FFmpeg retains it.
        unsafe
        {
            _pool.WrapIOSurface(image.Surface, destination);
        }
    }

    public override void Dispose()
    {
        _pool.Dispose();
        _device.Dispose();
    }
}
