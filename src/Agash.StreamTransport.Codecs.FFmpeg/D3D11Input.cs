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

// A Direct3D 11 texture handed to NVENC or AMF on the texture's device: read in place when it is
// exactly the picture, copied on the GPU into the encoder's surfaces when it is larger.
[SupportedOSPlatform("windows6.1")]
internal sealed class D3D11Input : EncoderInput
{
    private const uint BindRenderTarget = 0x20;
    private const uint BindShaderResource = 0x8;
    private const uint BindDecoder = 0x200;

    private readonly FF.HardwareDevice _device;
    private readonly FF.HardwareFramePool _pool;
    private readonly VideoSize _size;

    public D3D11Input(D3D11Image image, PixelFormat format, VideoSize size)
    {
        _size = size;

        // SAFETY: the texture of a borrowed frame is alive.
        _device = unsafe(FF.HardwareDevice.FromD3D11Texture(image.Texture));

        // A fixed texture array, which NVENC and AMF register once. Direct3D 11 needs a bind flag for
        // one: YUV surfaces are bound as decoder targets, RGB as render targets the encoder samples.
        FF.PixelFormat software = Formats.SurfaceSoftwareFormat(format);
        uint bind =
            software == FF.PixelFormat.Bgra ? BindRenderTarget | BindShaderResource : BindDecoder;
        _pool = FF.HardwareFramePool.Create(
            _device,
            FF.PixelFormat.D3D11,
            software,
            size.Width,
            size.Height,
            initialSize: 8,
            configure: pool =>
            {
                // SAFETY: a Direct3D 11 pool's context is of this type.
                unsafe
                {
                    ((AVD3D11VAFramesContext*)pool.Context->hwctx)->BindFlags = bind;
                }
            }
        );
    }

    public override FF.PixelFormat ContextFormat => FF.PixelFormat.D3D11;

    public override FF.HardwareFramePool Pool => _pool;

    public override FF.HardwareDevice Device => _device;

    public override void Prepare(in VideoFrame frame, long pts, FF.Frame destination)
    {
        if (!frame.Storage.TryGetValue(out D3D11Image image))
        {
            throw new ArgumentException("The frame is not a Direct3D 11 texture.", nameof(frame));
        }

        if (image.Sync.Kind == D3D11SyncKind.KeyedMutex)
        {
            throw new NotSupportedException(
                "Direct3D 11 frames synchronised by a keyed mutex are not supported; deliver them finished or fenced."
            );
        }

        // SAFETY of every call below: the texture and fence of a borrowed frame are alive, and FFmpeg takes its own
        // references to what it keeps.
        // A texture another queue is still writing (a Direct3D 12 processor's, shared in) is copied after a
        // GPU wait for its fence: the encoder submits its own work outside the device context, so only a
        // copy on the context is ordered after the wait. Its producer reuses the texture once the context
        // has run the copy.
        if (image.Sync.Kind == D3D11SyncKind.Fence)
        {
            unsafe
            {
                _pool.CopyFromD3D11Texture(
                    image.Texture,
                    image.Subresource,
                    destination,
                    new FF.D3D11FenceSync(image.Sync.Fence, image.Sync.Value)
                );
            }
        }
        // NVENC and AMF read any texture on their device, so a texture of exactly the picture is read in
        // place; a larger one (a decoder pads its surfaces) is copied, since the encoder reads it whole.
        else if (frame.Format.CodedSize == _size)
        {
            unsafe
            {
                _pool.WrapD3D11Texture(image.Texture, image.Subresource, destination);
            }
        }
        else
        {
            unsafe
            {
                _pool.CopyFromD3D11Texture(image.Texture, image.Subresource, destination);
            }
        }
    }

    public override void Dispose()
    {
        _pool.Dispose();
        _device.Dispose();
    }
}
