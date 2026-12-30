using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

// System memory straight into the encoder, for encoders that take it; a hardware encoder that does
// runs on the device given, which it owns.
internal sealed class SystemMemoryInput(PixelFormat format, FF.HardwareDevice? device = null)
    : EncoderInput
{
    private readonly FF.FramePool _pictures = new();

    public override FF.PixelFormat ContextFormat { get; } = Formats.ToFFmpeg(format);

    public override FF.HardwareDevice? Device => device;

    public override void Prepare(in VideoFrame frame, long pts, FF.Frame destination) =>
        LentFrame.Lend(in frame, destination, _pictures);

    public override void Dispose()
    {
        _pictures.Dispose();
        device?.Dispose();
        base.Dispose();
    }
}
