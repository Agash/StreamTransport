using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Direct3D12;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Windows.Tests;

[TestClass]
[OSCondition(OperatingSystems.Windows)]
public sealed class D3D11BridgeTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SharedTexture_OpensOnTheNativeDevice(bool nv12)
    {
        DXGI_FORMAT format = nv12
            ? DXGI_FORMAT.DXGI_FORMAT_NV12
            : DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM;
        using var gpu = TestGpu.Open();
        using var engine = new D3D12Engine(gpu.Device);
        RequireBridge(engine.Adapter);
        var bridge = D3D11Bridge.For(engine.Adapter);
        using ComPtr<ID3D12Resource> texture = engine.Memory.CreateTexture(
            format,
            256,
            256,
            unorderedAccess: false,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON,
            shared: true
        );
        using ComPtr<ID3D11Texture2D> opened = bridge.OpenTexture(engine.Device, texture);
        Assert.IsFalse(opened.IsNull);
    }

    [TestMethod]
    public void Nv12ForDirect3D11_ReachesAnEncoderPoolThroughTheFences()
    {
        // A grey picture, processed on Direct3D 12 for a consumer on a native Direct3D 11 device, is
        // copied into an FFmpeg Direct3D 11 pool the way the NVENC and AMF encoders take it: after a GPU
        // wait for the processor's fence. Mid grey is luma 126 and neutral chroma in BT.709 video range.
        const int Width = 64;
        const int Height = 32;
        using var gpu = TestGpu.Open();
        RequireBridge(gpu.Adapter);
        byte[] pixels = new byte[Width * Height * 4];
        pixels.AsSpan().Fill(128);
        D3D12Image source = gpu.Upload(
            DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
            Width,
            Height,
            pixels
        );
        D3D12VideoProcessorFactory factory = new();
        using IVideoProcessor processor = factory.Create(
            new VideoStreamDescription(
                VideoStorageKind.D3D12,
                PixelFormat.Bgra,
                new VideoSize(Width, Height),
                gpu.Adapter
            ),
            new VideoProcessing(
                new VideoConstraints([VideoStorageKind.D3D11], [PixelFormat.Nv12], gpu.Adapter)
            )
        );
        Assert.AreEqual(VideoStorageKind.D3D11, processor.Info.Output.Storage);

        using PoolCopy copy = new(Width, Height);
        for (int i = 0; i < 3; i++)
        {
            processor.Process(
                new VideoFrame(
                    new VideoStorage(source),
                    new VideoFormat(PixelFormat.Bgra, Width, Height),
                    MediaTimestamp.Captured(new MediaTime(i)),
                    color: VideoColor.Srgb,
                    retainer: new NotRetained()
                ),
                copy
            );
        }

        Assert.AreEqual(3, copy.Copied);
        // ! The test fails here when there is none.
        FF.ReadOnlyImagePlane luma = copy.Last!.GetPlane(0);
        FF.ReadOnlyImagePlane chroma = copy.Last.GetPlane(1);
        for (int row = 0; row < Height; row++)
        {
            foreach (byte y in luma.GetRow(row))
            {
                Assert.AreEqual(126, y, 1);
            }
        }

        foreach (byte c in chroma.GetRow(0))
        {
            Assert.AreEqual(128, c, 1);
        }
    }

    // A runner's software adapter has no Direct3D 11 video device to share into.
    private static void RequireBridge(GpuIdentity adapter)
    {
        if (!D3D11Bridge.IsAvailable(adapter))
        {
            Assert.Inconclusive($"{adapter} has no Direct3D 11 video device.");
        }
    }

    // Takes each frame as D3D11Input does for a fenced texture: a GPU-ordered copy into its own pool.
    private sealed class PoolCopy(int width, int height) : IVideoFrameConsumer, IDisposable
    {
        private readonly D3D11Copies _copies = new(new VideoSize(width, height));

        public int Copied { get; private set; }

        public FF.Frame? Last { get; private set; }

        public void OnFrame(in VideoFrame frame)
        {
            Assert.IsTrue(frame.Storage.TryGetValue(out D3D11Image image));
            Assert.AreEqual(D3D11SyncKind.Fence, image.Sync.Kind);
            Last?.Dispose();
            Last = _copies.Read(image);
            Copied++;
        }

        public void Dispose()
        {
            Last?.Dispose();
            _copies.Dispose();
        }
    }
}
