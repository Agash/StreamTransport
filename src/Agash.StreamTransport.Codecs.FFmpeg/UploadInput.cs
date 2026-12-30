using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

// System memory uploaded into the encoder's surfaces, for encoders that take only surfaces.
internal sealed class UploadInput(FF.HardwareDevice device, PixelFormat format, VideoSize size)
    : EncoderInput
{
    private readonly FF.HardwareDevice _device = device;
    private readonly FF.HardwareFramePool _pool = FF.HardwareFramePool.Create(
        device,
        device.SurfaceFormat,
        Formats.ToFFmpeg(format),
        size.Width,
        size.Height
    );
    private readonly FF.Frame _staging = new();
    private readonly FF.FramePool _pictures = new();

    public override FF.PixelFormat ContextFormat => _pool.Format;

    public override FF.HardwareFramePool Pool => _pool;

    public override void Prepare(in VideoFrame frame, long pts, FF.Frame destination)
    {
        LentFrame.Lend(in frame, _staging, _pictures);
        try
        {
            _pool.Upload(_staging, destination);
        }
        finally
        {
            // Uploaded or not, the producer gets its picture back.
            _staging.Reset();
        }
    }

    public override void Dispose()
    {
        _staging.Dispose();
        _pictures.Dispose();
        _pool.Dispose();
        _device.Dispose();
        base.Dispose();
    }
}
