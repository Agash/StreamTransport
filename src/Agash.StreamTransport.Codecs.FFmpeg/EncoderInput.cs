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

// Turns a borrowed Media frame into the FFmpeg frame an encoder takes. One per storage kind, chosen
// when the encoder opens on its first frame; the frame's device decides the encoder's device, so an
// input from another GPU than the one it opened on is refused.
internal abstract class EncoderInput : IDisposable
{
    // The pixel format the encoder context is opened with: a hardware format for surface input.
    public abstract FF.PixelFormat ContextFormat { get; }

    // The surfaces the encoder draws from, for surface input.
    public virtual FF.HardwareFramePool? Pool => null;

    // The device the encoder runs on, when it needs one given explicitly.
    public virtual FF.HardwareDevice? Device => null;

    // Fills destination from the frame, sent with a pts; the encoder takes its own reference to what it
    // keeps.
    public abstract void Prepare(in VideoFrame frame, long pts, FF.Frame destination);

    // The encoder has read every frame sent up to and including a pts, whose producers get them back
    // next.
    public virtual void Read(long pts) { }

    public virtual void Dispose() { }
}
