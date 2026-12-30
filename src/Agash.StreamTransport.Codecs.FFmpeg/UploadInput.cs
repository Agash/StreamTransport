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

// System memory uploaded into the encoder's surfaces, for encoders that take only surfaces.
internal sealed class UploadInput : EncoderInput
{
    private readonly FF.HardwareDevice _device;
    private readonly FF.HardwareFramePool _pool;
    private readonly FF.Frame _staging = new();
    private readonly FF.FramePool _pictures = new();

    // Takes ownership of the device.
    public UploadInput(FF.HardwareDevice device, PixelFormat format, VideoSize size)
    {
        _device = device;
        _pool = FF.HardwareFramePool.Create(
            device,
            device.SurfaceFormat,
            Formats.ToFFmpeg(format),
            size.Width,
            size.Height
        );
    }

    public override FF.PixelFormat ContextFormat => _pool.Format;

    public override FF.HardwareFramePool Pool => _pool;

    public override void Prepare(in VideoFrame frame, long pts, FF.Frame destination)
    {
        FFmpegFrames.CopyFrom(in frame, _staging, _pictures);
        _pool.Upload(_staging, destination);
    }

    public override void Dispose()
    {
        _staging.Dispose();
        _pictures.Dispose();
        _pool.Dispose();
        _device.Dispose();
    }
}
