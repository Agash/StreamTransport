using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Media.Tests;

[TestClass]
public sealed class VideoFrameTests
{
    [TestMethod]
    public void Retain_CpuFrameWithoutRetainer_CopiesIntoAnOwnedLease()
    {
        byte[] pixels = [.. Enumerable.Range(0, 16).Select(static i => (byte)i)];
        VideoFrameLease lease = Deliver(pixels);
        pixels.AsSpan().Clear();

        using (lease)
        {
            VideoFrame kept = lease.Frame;
            Assert.AreEqual(15, kept.GetPlane(0)[15]);
            Assert.AreEqual(PixelFormat.Bgra, kept.Format.PixelFormat);
        }

        Assert.IsTrue(lease.IsDisposed);
        _ = Assert.ThrowsExactly<ObjectDisposedException>(() => lease.Frame.Duration);
        lease.Dispose();
    }

    [TestMethod]
    public void Retain_FrameWithSeparatePlanes_KeepsEachPlaneAtItsStride()
    {
        // NV12 4x2 with padded rows: luma stride 8, chroma stride 6, each plane its own buffer.
        byte[] luma = [.. Enumerable.Range(0, 16).Select(static i => (byte)i)];
        byte[] chroma = [.. Enumerable.Range(100, 6).Select(static i => (byte)i)];
        var frame = VideoFrame.FromPlanes(
            new VideoFormat(PixelFormat.Nv12, 4, 2),
            MediaTimestamp.Captured(new MediaTime(9)),
            luma,
            8,
            chroma,
            6
        );

        Assert.AreEqual(2, frame.PlaneCount);
        using VideoFrameLease lease = frame.Retain();
        luma.AsSpan().Clear();
        chroma.AsSpan().Clear();

        VideoFrame kept = lease.Frame;
        Assert.IsTrue(kept.Storage.TryGetValue(out CpuImage image));
        Assert.AreEqual(8, image.Planes[0].Stride);
        Assert.AreEqual(6, image.Planes[1].Stride);
        Assert.AreEqual(15, kept.GetPlane(0)[15]);
        Assert.AreEqual(105, kept.GetPlane(1)[5]);
        Assert.AreEqual(6, kept.GetPlane(1).Length);
    }

    [TestMethod]
    public void Construct_PlanesMissingForTheFormat_IsRefused() =>
        _ = Assert.ThrowsExactly<ArgumentException>(static () =>
            VideoFrame.FromPlanes(
                new VideoFormat(PixelFormat.I420, 2, 2),
                MediaTimestamp.Captured(MediaTime.Zero),
                new byte[4],
                2,
                new byte[1],
                1
            )
        );

    [TestMethod]
    public void Retain_GpuFrameWithoutRetainer_IsRefused() =>
        _ = Assert.ThrowsExactly<NotSupportedException>(static () =>
        {
            VideoFrame frame = new(
                // SAFETY: nothing here reads the texture.
                unsafe(new D3D11Image(1, 0, GpuIdentity.FromAdapterLuid(1))),
                new VideoFormat(PixelFormat.Bgra, 2, 2),
                MediaTimestamp.Captured(MediaTime.Zero)
            );
            _ = frame.Retain();
        });

    [TestMethod]
    public void Constraints_Accepts_ChecksStorageFormatAndDevice()
    {
        var gpu = GpuIdentity.FromDrmDevice(0xE280);
        VideoConstraints constraints = new(
            [VideoStorageKind.DmaBuf, VideoStorageKind.Cpu],
            [PixelFormat.Nv12],
            gpu
        );
        VideoStorage onGpu = new DmaBufImage([new DmaBufPlane(3, 0, 64)], 0, 0, gpu);
        VideoStorage elsewhere = new DmaBufImage(
            [new DmaBufPlane(3, 0, 64)],
            0,
            0,
            GpuIdentity.FromDrmDevice(1)
        );

        Assert.IsTrue(constraints.Accepts(onGpu, PixelFormat.Nv12));
        Assert.IsFalse(constraints.Accepts(elsewhere, PixelFormat.Nv12));
        Assert.IsFalse(constraints.Accepts(onGpu, PixelFormat.Bgra));
    }

    private static VideoFrameLease Deliver(byte[] pixels)
    {
        VideoFormat format = new(PixelFormat.Bgra, 2, 2);
        VideoFrame frame = new(
            new CpuImage(PlaneLayout.Packed(format.PixelFormat, format.CodedSize)),
            format,
            MediaTimestamp.Captured(new MediaTime(5)),
            pixels
        );
        return frame.Retain();
    }
}
