using Agash.StreamTransport.Media;
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.D3D11VAExtensions;
using static FFmpeg.Interop.HardwareFrameExtensions;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Windows.Tests;

// Copies Direct3D 11 textures into an FFmpeg pool on their device, as NVENC and AMF are given them, after a wait on
// the GPU for the frame's fence when it has one.
internal sealed class D3D11Copies(VideoSize size) : IDisposable
{
    private const uint BindDecoder = 0x200;

    private FF.HardwareDevice? _device;
    private FF.HardwareFramePool? _pool;

    // The texture's picture in memory; the caller's to dispose.
    public FF.Frame Read(D3D11Image image)
    {
        using FF.Frame copy = new();

        // SAFETY: the texture and fence are those of a frame that is lent or kept.
        unsafe
        {
            _device ??= FF.HardwareDevice.FromD3D11Texture(image.Texture);
            _pool ??= FF.HardwareFramePool.Create(
                _device,
                FF.PixelFormat.D3D11,
                FF.PixelFormat.Nv12,
                size.Width,
                size.Height,
                initialSize: 4,
                configure: static pool =>
                {
                    unsafe
                    {
                        ((AVD3D11VAFramesContext*)pool.Context->hwctx)->BindFlags = BindDecoder;
                    }
                }
            );
            if (image.Sync.Kind == D3D11SyncKind.Fence)
            {
                _pool.CopyFromD3D11Texture(
                    image.Texture,
                    image.Subresource,
                    copy,
                    new FF.D3D11FenceSync(image.Sync.Fence, image.Sync.Value)
                );
            }
            else
            {
                _pool.CopyFromD3D11Texture(image.Texture, image.Subresource, copy);
            }
        }

        FF.Frame memory = new();
        copy.TransferTo(memory);
        return memory;
    }

    public void Dispose()
    {
        _pool?.Dispose();
        _device?.Dispose();
    }
}
