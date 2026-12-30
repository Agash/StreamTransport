using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Media.Tests;

[TestClass]
public sealed class VideoStorageTests
{
    [TestMethod]
    public void Switch_EveryCase_MatchesWithoutAllocating()
    {
        VideoStorage[] storages =
        [
            new CpuImage(PlaneLayout.Packed(PixelFormat.Nv12, new VideoSize(64, 64))),
            // SAFETY: nothing here reads the textures.
            unsafe(new D3D11Image(1, 0, GpuIdentity.FromAdapterLuid(7))),
            unsafe(new IOSurfaceImage(2, GpuIdentity.FromMetalRegistryId(8))),
            new DmaBufImage(
                [new DmaBufPlane(3, 0, 64)],
                0x3231564E,
                0,
                GpuIdentity.FromDrmDevice(9)
            ),
        ];
        _ = Describe(storages[0]);

        long before = GC.GetAllocatedBytesForCurrentThread();
        int sum = 0;
        for (int i = 0; i < 1000; i++)
        {
            foreach (VideoStorage storage in storages)
            {
                sum += Describe(storage);
            }
        }

        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.AreEqual(1000 * (64 + 1 + 2 + 3), sum);
    }

    [TestMethod]
    public void Device_GpuStorages_NameTheirGpu()
    {
        // SAFETY: nothing here reads the texture.
        VideoStorage gpu = unsafe(new D3D11Image(1, 0, GpuIdentity.FromAdapterLuid(7)));
        VideoStorage cpu = new CpuImage(PlaneLayout.Packed(PixelFormat.Bgra, new VideoSize(2, 2)));

        Assert.AreEqual(GpuIdentity.FromAdapterLuid(7), gpu.Device);
        Assert.IsNull(cpu.Device);
    }

    private static int Describe(VideoStorage storage) =>
        storage switch
        {
            CpuImage cpu => cpu.Planes[0].Stride,
            D3D12Image d3d12 => (int)d3d12.Resource,
            D3D11Image d3d11 => (int)d3d11.Texture,
            IOSurfaceImage surface => (int)surface.Surface,
            DmaBufImage dmaBuf => dmaBuf[0].Fd,
        };
}
