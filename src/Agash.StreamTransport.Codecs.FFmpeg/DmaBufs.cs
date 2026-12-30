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

// Media's DMA-BUF pictures as FFmpeg describes them.
[SupportedOSPlatform("linux")]
internal static class DmaBufs
{
    private static readonly TimeSpan WriterTimeout = TimeSpan.FromSeconds(1);

    // The frame's picture.
    public static DmaBufImage Picture(in VideoFrame frame) =>
        frame.Storage.TryGetValue(out DmaBufImage image)
            ? image
            : throw new ArgumentException("The frame is not a DMA-BUF.", nameof(frame));

    // Blocks until a picture that carries a sync point is written, for a reader that cannot wait on the
    // GPU; a picture without one is finished when it is delivered.
    public static void WaitUntilWritten(in DmaBufImage image)
    {
        if (image.Sync is { } sync)
        {
            DrmSync.Wait(
                in sync,
                image.Device
                    ?? throw new ArgumentException(
                        "A picture with a sync point names the GPU it is on.",
                        nameof(image)
                    ),
                WriterTimeout
            );
        }
    }

    // One layer in the picture's DRM format. Planes in one DMA-BUF are one object, whichever descriptor
    // each came with: importers take frames made of a single object, and a producer may hand every plane
    // its own descriptor.
    public static FF.DrmPrimeImage ToDrmPrime(DmaBufImage image)
    {
        var objects = ImmutableArray.CreateBuilder<FF.DrmObject>(image.PlaneCount);
        var identities = new List<(ulong, ulong)>(image.PlaneCount);
        var planes = ImmutableArray.CreateBuilder<FF.DrmPlane>(image.PlaneCount);
        for (int i = 0; i < image.PlaneCount; i++)
        {
            DmaBufPlane plane = image[i];
            (ulong, ulong) identity = DmaBufIdentity.Of(plane.Fd);
            int index = identities.IndexOf(identity);
            if (index < 0)
            {
                index = objects.Count;
                identities.Add(identity);
                objects.Add(new FF.DrmObject(plane.Fd, 0, image.Modifier));
            }

            planes.Add(new FF.DrmPlane(index, plane.Offset, plane.Stride));
        }

        return new FF.DrmPrimeImage(
            objects.DrainToImmutable(),
            [new FF.DrmLayer(image.DrmFormat, planes.DrainToImmutable())]
        );
    }
}
