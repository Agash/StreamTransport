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

// A buffer and the layout read from it, keyed by the buffers' identities so a descriptor number reused for
// another buffer is another key: the same DMA-BUF described another way is another import. Made from the
// picture without allocating, so an import seen before is found without building its descriptor.
[SupportedOSPlatform("linux")]
internal readonly record struct ImportKey(
    (ulong Device, ulong Inode) Buffer,
    (ulong Device, ulong Inode) LastBuffer,
    ulong Modifier,
    long Plane0,
    long Pitch0,
    long Plane1,
    long Pitch1,
    long Plane2,
    long Pitch2
)
{
    // Every plane in the buffer the first is in.
    public bool InOneBuffer => Buffer == LastBuffer;

    public static ImportKey Of(in DmaBufImage image)
    {
        (ulong, ulong) buffer = DmaBufIdentity.Of(image[0].Fd);
        (ulong, ulong) last = buffer;
        for (int i = 1; i < image.PlaneCount; i++)
        {
            if (image[i].Fd != image[0].Fd)
            {
                (ulong, ulong) other = DmaBufIdentity.Of(image[i].Fd);
                if (other != buffer)
                {
                    last = other;
                }
            }
        }

        return new(
            buffer,
            last,
            image.Modifier,
            image[0].Offset,
            image[0].Stride,
            image.PlaneCount > 1 ? image[1].Offset : -1,
            image.PlaneCount > 1 ? image[1].Stride : -1,
            image.PlaneCount > 2 ? image[2].Offset : -1,
            image.PlaneCount > 2 ? image[2].Stride : -1
        );
    }
}
