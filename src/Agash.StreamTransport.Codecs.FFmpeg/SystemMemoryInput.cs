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

// System memory straight into the encoder, for encoders that take it; a hardware encoder that does
// runs on the device given, which it owns.
internal sealed class SystemMemoryInput(PixelFormat format, FF.HardwareDevice? device = null)
    : EncoderInput
{
    private readonly FF.FramePool _pictures = new();

    public override FF.PixelFormat ContextFormat { get; } = Formats.ToFFmpeg(format);

    public override FF.HardwareDevice? Device => device;

    public override void Prepare(in VideoFrame frame, long pts, FF.Frame destination) =>
        FFmpegFrames.CopyFrom(in frame, destination, _pictures);

    public override void Dispose()
    {
        _pictures.Dispose();
        device?.Dispose();
    }
}
