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

// A Direct3D 12 resource handed to a Direct3D 12 encoder as it is, ordered after its producer's queue.
[SupportedOSPlatform("windows10.0.10240")]
internal sealed class D3D12Input : EncoderInput
{
    private readonly FF.HardwareDevice _device;
    private readonly FF.HardwareFramePool _pool;
    private readonly VideoSize _size;

    public D3D12Input(D3D12Image image, PixelFormat format, VideoSize size)
    {
        _size = size;

        // SAFETY: the resource of a borrowed frame is alive.
        _device = unsafe(FF.HardwareDevice.FromD3D12Resource(image.Resource));
        _pool = FF.HardwareFramePool.Create(
            _device,
            FF.PixelFormat.D3D12,
            Formats.SurfaceSoftwareFormat(format),
            size.Width,
            size.Height
        );
    }

    public override FF.PixelFormat ContextFormat => FF.PixelFormat.D3D12;

    public override FF.HardwareFramePool Pool => _pool;

    public override FF.HardwareDevice Device => _device;

    // A single texture whose picture starts at its top-left corner is read in place, a decoder's surface
    // padded to its block size included: the encoder reads the picture's size from the corner. A slice
    // of an array is first copied on the GPU, since the encoder reads whole single textures. Either way
    // the encoder is ordered after the producer on the GPU.
    public override void Prepare(in VideoFrame frame, long pts, FF.Frame destination)
    {
        if (!frame.Storage.TryGetValue(out D3D12Image image))
        {
            throw new ArgumentException("The frame is not a Direct3D 12 resource.", nameof(frame));
        }

        if (frame.Format.VisibleRect.X != 0 || frame.Format.VisibleRect.Y != 0)
        {
            throw new NotSupportedException(
                "A Direct3D 12 picture is read from its texture's top-left corner; this one is offset."
            );
        }

        // SAFETY of every call below: the resource, fence and queue of a borrowed frame are alive, and FFmpeg takes its
        // own references to what it keeps.
        bool inPlace = image.Subresource == 0;
        D3D12Sync sync = image.Sync;
        if (inPlace && sync.Fence != 0 && sync.ProducerQueue == 0)
        {
            unsafe
            {
                _pool.WrapD3D12Texture(image.Resource, sync.Fence, sync.Value, destination);
            }
        }
        else if (inPlace)
        {
            unsafe
            {
                _pool.WrapD3D12Texture(image.Resource, sync.ProducerQueue, destination);
            }
        }
        else if (sync.ProducerQueue == 0)
        {
            unsafe
            {
                _pool.CopyFromD3D12Texture(
                    image.Resource,
                    image.Subresource,
                    sync.Fence,
                    sync.Value,
                    destination
                );
            }
        }
        else
        {
            throw new NotSupportedException(
                "A Direct3D 12 frame larger than the picture is copied, and the copy is ordered by a fence: give the frame's fence."
            );
        }
    }

    public override void Dispose()
    {
        _pool.Dispose();
        _device.Dispose();
    }
}
