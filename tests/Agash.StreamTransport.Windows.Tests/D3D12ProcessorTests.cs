using System.Numerics;
using Agash.StreamTransport.Codecs.FFmpeg;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Direct3D12;

namespace Agash.StreamTransport.Windows.Tests;

[TestClass]
[OSCondition(OperatingSystems.Windows)]
public sealed class D3D12ProcessorTests
{
    private const int Width = 64;
    private const int Height = 32;
    private static readonly D3D12VideoProcessorFactory _factory = new();

    // The size of a texture that holds a picture with room around it.
    private static readonly VideoSize _around = new(128, 64);

    [TestMethod]
    [DataRow(PixelFormat.Bgra)]
    [DataRow(PixelFormat.Rgba)]
    public void RgbToNv12_MatchesTheBt709MatrixWithLeftSitedChroma(PixelFormat format)
    {
        using var gpu = TestGpu.Open();
        byte[] pixels = Picture(format);
        Kept output = Run(
            gpu,
            format,
            pixels,
            new VideoProcessing(Nv12Output(gpu)),
            out VideoProcessorInfo info
        );

        Assert.AreEqual(new VideoSize(Width, Height), info.Output.Size);
        byte[][] planes = gpu.Download(output.Image, 2);
        (Vector4 y, Vector4 cb, Vector4 cr) = ColorConversion.RgbToYCbCr(VideoColor.Bt709);
        for (int row = 0; row < Height; row += 2)
        {
            for (int x = 0; x < Width; x += 2)
            {
                Vector3 rgb = Rgb(pixels, format, x, row);
                // Chroma is left-sited: a [1 2 1] filter over the column before the block and the
                // block's two, which are alike, as its two rows are.
                Vector3 sited = (Rgb(pixels, format, Math.Max(x - 1, 0), row) + (3 * rgb)) / 4;
                Assert.AreEqual(
                    Apply(y, rgb) * 255,
                    planes[0][(row * Width) + x],
                    1.0,
                    $"Luma at {x},{row}."
                );
                int c = (row / 2 * Width) + x;
                Assert.AreEqual(Apply(cb, sited) * 255, planes[1][c], 1.0, $"Cb at {x},{row}.");
                Assert.AreEqual(Apply(cr, sited) * 255, planes[1][c + 1], 1.0, $"Cr at {x},{row}.");
            }
        }

        Assert.AreEqual(VideoColor.Bt709, output.Color);
    }

    // Where the device stores to NV12, the shader writes the output's two planes in place, with no
    // second pass copying intermediate planes in.
    [TestMethod]
    public void Nv12Output_IsWrittenInPlace_WhereTheDeviceStoresNv12()
    {
        using var gpu = TestGpu.Open();
        using (D3D12Engine engine = new(gpu.Device))
        {
            if (!engine.Memory.StoresNv12)
            {
                Assert.Inconclusive("This GPU stores to NV12 only through separate planes.");
            }
        }

        Kept output = Run(
            gpu,
            PixelFormat.Bgra,
            Picture(PixelFormat.Bgra),
            new VideoProcessing(Nv12Output(gpu), Alpha: AlphaLayout.PackSideBySide),
            out _
        );

        Assert.IsTrue(
            D3D12Memory
                .Describe(D3D12Engine.TextureOf(output.Image))
                .Flags.HasFlag(D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS)
        );
    }

    [TestMethod]
    public void AlphaPack_OddColourWidth_IsRefused()
    {
        using var gpu = TestGpu.Open();
        VideoStreamDescription odd = new(
            VideoStorageKind.D3D12,
            PixelFormat.Bgra,
            new VideoSize(1919, 1080),
            gpu.Adapter
        );

        // The packed frame is 3838 wide, even, but a 4:2:0 chroma block would straddle the halves.
        Assert.IsNull(
            _factory.QueryCapabilities(
                odd,
                new VideoProcessing(Nv12Output(gpu), Alpha: AlphaLayout.PackSideBySide)
            )
        );
    }

    [TestMethod]
    public void AlphaPack_PutsAlphaInTheRightHalfLumaWithNeutralChroma()
    {
        using var gpu = TestGpu.Open();
        byte[] pixels = Picture(PixelFormat.Bgra);
        Kept output = Run(
            gpu,
            PixelFormat.Bgra,
            pixels,
            new VideoProcessing(Nv12Output(gpu), Alpha: AlphaLayout.PackSideBySide),
            out VideoProcessorInfo info
        );

        Assert.AreEqual(new VideoSize(Width * 2, Height), info.Output.Size);
        byte[][] planes = gpu.Download(output.Image, 2);
        for (int row = 0; row < Height; row += 2)
        {
            for (int x = 0; x < Width; x += 2)
            {
                double alpha = pixels[(((row * Width) + x) * 4) + 3];
                Assert.AreEqual(
                    16 + (219 * alpha / 255),
                    planes[0][(row * Width * 2) + Width + x],
                    1.0
                );
                int c = (row / 2 * Width * 2) + Width + x;
                Assert.AreEqual(128, planes[1][c], 1.0);
                Assert.AreEqual(128, planes[1][c + 1], 1.0);
            }
        }
    }

    [TestMethod]
    public void AlphaPack_ToMemory_ReadsBackThePackedPicture()
    {
        using var gpu = TestGpu.Open();
        byte[] pixels = Picture(PixelFormat.Bgra);
        Kept output = Run(
            gpu,
            PixelFormat.Bgra,
            pixels,
            new VideoProcessing(
                VideoConstraints.Cpu(PixelFormat.Nv12),
                Alpha: AlphaLayout.PackSideBySide
            ),
            out VideoProcessorInfo info
        );

        Assert.AreEqual(VideoStorageKind.Cpu, info.Output.Storage);
        Assert.AreEqual(new VideoSize(Width * 2, Height), info.Output.Size);
        VideoFrame frame = output.Lease.Frame;
        Assert.IsTrue(frame.Storage.TryGetValue(out CpuImage image));
        ReadOnlySpan<byte> luma = frame.GetPlane(0);
        ReadOnlySpan<byte> chroma = frame.GetPlane(1);
        for (int row = 0; row < Height; row += 2)
        {
            for (int x = 0; x < Width; x += 2)
            {
                double alpha = pixels[(((row * Width) + x) * 4) + 3];
                Assert.AreEqual(
                    16 + (219 * alpha / 255),
                    luma[(row * image.Planes[0].Stride) + Width + x],
                    1.0
                );
                Assert.AreEqual(128, chroma[(row / 2 * image.Planes[1].Stride) + Width + x], 1.0);
            }
        }

        output.Lease.Dispose();
    }

    [TestMethod]
    [DataRow(AlphaLayout.PackSideBySide, false)]
    [DataRow(AlphaLayout.PackStacked, false)]
    [DataRow(AlphaLayout.PackSideBySide, true)]
    [DataRow(AlphaLayout.PackStacked, true)]
    public void PackThenUnpack_ReturnsAColourRampAndAlpha(AlphaLayout layout, bool fromMemory)
    {
        using var gpu = TestGpu.Open();
        byte[] pixels = Ramp();
        VideoProcessing pack = new(Nv12Output(gpu), Alpha: layout);
        Kept packed = fromMemory
            ? RunFromMemory(pixels, pack, out VideoProcessorInfo packing)
            : Run(gpu, PixelFormat.Bgra, pixels, pack, out packing);
        VideoSize packedSize = layout.PackedSize(new VideoSize(Width, Height));
        Assert.AreEqual(packedSize, packing.Output.Size);

        Kept unpacked = Run(
            gpu,
            packed,
            new VideoStreamDescription(
                VideoStorageKind.D3D12,
                PixelFormat.Nv12,
                packedSize,
                gpu.Adapter
            ),
            new VideoProcessing(
                new VideoConstraints([VideoStorageKind.D3D12], [PixelFormat.Bgra], gpu.Adapter),
                Alpha: layout.Unpacking()
            ),
            out VideoProcessorInfo info
        );

        Assert.AreEqual(new VideoSize(Width, Height), info.Output.Size);
        byte[] back = gpu.Download(unpacked.Image, 1)[0];
        // Inside the border, where neither shader clamps, a ramp comes back as it went.
        for (int y = 1; y < Height - 1; y++)
        {
            for (int x = 1; x < Width - 1; x++)
            {
                for (int k = 0; k < 4; k++)
                {
                    int i = (((y * Width) + x) * 4) + k;
                    Assert.AreEqual(pixels[i], back[i], 2.0, $"{"BGRA"[k]} at {x},{y}.");
                }
            }
        }
    }

    [TestMethod]
    public void Nv12ToBgra_ExpandsVideoRangeGrey()
    {
        using var gpu = TestGpu.Open();
        byte[] luma = [.. Enumerable.Repeat((byte)128, Width * Height)];
        byte[] chroma = [.. Enumerable.Repeat((byte)128, Width * Height / 2)];
        D3D12Image texture = gpu.Upload(DXGI_FORMAT.DXGI_FORMAT_NV12, Width, Height, luma, chroma);

        Kept output = Run(
            gpu,
            texture,
            PixelFormat.Nv12,
            new VideoStreamDescription(
                VideoStorageKind.D3D12,
                PixelFormat.Nv12,
                new VideoSize(Width, Height),
                gpu.Adapter
            ),
            new VideoProcessing(
                new VideoConstraints(
                    [VideoStorageKind.D3D12],
                    [PixelFormat.Rgba, PixelFormat.Bgra],
                    gpu.Adapter
                )
            ),
            VideoColor.Bt709,
            out VideoProcessorInfo info
        );

        Assert.AreEqual(PixelFormat.Rgba, info.Output.PixelFormat, "the sink's first choice");
        byte[] rgba = gpu.Download(output.Image, 1)[0];
        Assert.AreSequenceEqual(new byte[] { 130, 130, 130, 255 }, rgba[..4]);
        Assert.AreEqual(VideoColor.Srgb, output.Color);
    }

    [TestMethod]
    public void QueryCapabilities_RefusesWhatItCannotDo()
    {
        VideoStreamDescription bgra = new(
            VideoStorageKind.D3D12,
            PixelFormat.Bgra,
            new VideoSize(64, 32)
        );
        VideoConstraints nv12 = new([VideoStorageKind.D3D12], [PixelFormat.Nv12]);

        Assert.AreEqual(
            VideoStorageKind.D3D12,
            _factory
                .QueryCapabilities(
                    bgra with
                    {
                        Storage = VideoStorageKind.Cpu,
                    },
                    new VideoProcessing(nv12, Alpha: AlphaLayout.PackStacked)
                )
                ?.Output.Storage,
            "RGB in memory is converted and packed on the GPU for a consumer there"
        );
        Assert.IsNull(
            _factory.QueryCapabilities(
                bgra with
                {
                    Storage = VideoStorageKind.Cpu,
                },
                new VideoProcessing(VideoConstraints.Cpu(PixelFormat.Nv12))
            ),
            "a consumer in memory is left to a processor in memory"
        );
        Assert.AreEqual(
            VideoStorageKind.Cpu,
            _factory
                .QueryCapabilities(
                    bgra,
                    new VideoProcessing(VideoConstraints.Cpu(PixelFormat.Nv12))
                )
                ?.Output.Storage,
            "a consumer in memory gets the result read back"
        );
        Assert.IsNull(
            _factory.QueryCapabilities(
                bgra,
                new VideoProcessing(nv12, Alpha: AlphaLayout.UnpackSideBySide)
            )
        );
        Assert.IsNull(
            _factory.QueryCapabilities(
                bgra with
                {
                    Size = new VideoSize(63, 32),
                },
                new VideoProcessing(nv12)
            )
        );
        Assert.IsNull(
            _factory.QueryCapabilities(
                bgra with
                {
                    PixelFormat = PixelFormat.Nv12,
                },
                new VideoProcessing(
                    new VideoConstraints([VideoStorageKind.D3D12], [PixelFormat.Bgra]),
                    new VideoSize(32, 16)
                )
            ),
            "NV12 to RGB does not scale"
        );
        // ! The test fails here when there is none.
        Assert.AreEqual(
            new VideoSize(32, 16),
            _factory
                .QueryCapabilities(bgra, new VideoProcessing(nv12, new VideoSize(32, 16)))!
                .Output.Size,
            "RGB to NV12 scales"
        );
    }

    [TestMethod]
    public void CpuBgra_IsUploadedAsItIs()
    {
        using var gpu = TestGpu.Open();
        byte[] pixels = Picture(PixelFormat.Bgra);
        using IVideoProcessor processor = _factory.Create(
            new VideoStreamDescription(VideoStorageKind.Cpu, PixelFormat.Bgra, new(Width, Height)),
            new VideoProcessing(
                new VideoConstraints([VideoStorageKind.D3D12], [PixelFormat.Bgra], gpu.Adapter)
            )
        );
        Keeper keeper = new();

        processor.Process(
            new VideoFrame(
                new CpuImage(PlaneLayout.Packed(PixelFormat.Bgra, new(Width, Height))),
                new VideoFormat(PixelFormat.Bgra, Width, Height),
                MediaTimestamp.Captured(new MediaTime(42)),
                pixels,
                VideoColor.Srgb
            ),
            keeper
        );

        // ! The test fails here when there is none.
        Kept output = keeper.Kept!;
        Assert.AreEqual(VideoStorageKind.D3D12, output.Lease.Frame.Storage.Kind);
        Assert.AreEqual(gpu.Adapter, output.Image.Adapter);
        Assert.AreSequenceEqual(pixels, gpu.Download(output.Image, 1)[0]);
        output.Lease.Dispose();
    }

    // A camera's picture sent with alpha has none of its own: its packed half is opaque, and it never leaves the GPU.
    [TestMethod]
    public void OpaqueNv12_PacksAnOpaqueHalfThroughAChainOnTheGpu()
    {
        using var gpu = TestGpu.Open();
        MediaCodecRegistry registry = new([], [], [_factory], [], []);
        byte[] luma = [.. Enumerable.Repeat((byte)128, Width * Height)];
        byte[] chroma = [.. Enumerable.Repeat((byte)128, Width * Height / 2)];
        D3D12Image texture = gpu.Upload(DXGI_FORMAT.DXGI_FORMAT_NV12, Width, Height, luma, chroma);
        Assert.IsTrue(
            registry.TryCreateVideoProcessor(
                new VideoStreamDescription(
                    VideoStorageKind.D3D12,
                    PixelFormat.Nv12,
                    new VideoSize(Width, Height),
                    gpu.Adapter
                ),
                new VideoProcessing(
                    new VideoConstraints([VideoStorageKind.D3D12], [PixelFormat.Nv12], gpu.Adapter),
                    Alpha: AlphaLayout.PackStacked
                ),
                out IVideoProcessor? chain
            )
        );
        using (chain)
        {
            Keeper keeper = new();
            chain.Process(
                new VideoFrame(
                    new VideoStorage(texture),
                    new VideoFormat(PixelFormat.Nv12, Width, Height),
                    MediaTimestamp.Captured(new MediaTime(42)),
                    color: VideoColor.Bt709,
                    retainer: new NotRetained()
                ),
                keeper
            );
            // ! The test fails here when there is none.
            Kept output = keeper.Kept!;
            Assert.AreEqual(new VideoSize(Width, Height * 2), chain.Info.Output.Size);
            byte[] packed = gpu.Download(output.Image, 2)[0];
            Assert.AreEqual(128, packed[0], 1.0, "colour");
            Assert.AreEqual(235, packed[Width * (Height + 2)], 1.0, "alpha");
            output.Lease.Dispose();
        }
    }

    [TestMethod]
    public void Yuva420InMemory_ReachesAnRgbTextureThroughAChain()
    {
        using var gpu = TestGpu.Open();
        MediaCodecRegistry registry = new(
            [],
            [],
            [new FFmpegVideoProcessorFactory(), _factory],
            [],
            []
        );
        VideoSize size = new(Width, Height);
        byte[] yuva = new byte[PlaneLayout.PackedSize(PixelFormat.Yuva420, size)];
        var layout = PlaneLayout.Packed(PixelFormat.Yuva420, size);
        yuva.AsSpan(0, layout[1].Offset).Fill(128);
        yuva.AsSpan(layout[1].Offset, layout[3].Offset - layout[1].Offset).Fill(128);
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                yuva[layout[3].Offset + (y * Width) + x] = (byte)(x * 255 / (Width - 1));
            }
        }

        Assert.IsTrue(
            registry.TryCreateVideoProcessor(
                new VideoStreamDescription(VideoStorageKind.Cpu, PixelFormat.Yuva420, size),
                new VideoProcessing(
                    new VideoConstraints([VideoStorageKind.D3D12], [PixelFormat.Bgra], gpu.Adapter)
                ),
                out IVideoProcessor? chain
            )
        );
        using (chain)
        {
            Keeper keeper = new();
            chain.Process(
                new VideoFrame(
                    new CpuImage(layout),
                    new VideoFormat(PixelFormat.Yuva420, Width, Height),
                    MediaTimestamp.Captured(new MediaTime(42)),
                    yuva,
                    VideoColor.Bt709
                ),
                keeper
            );

            // ! The test fails here when there is none.
            Kept output = keeper.Kept!;
            byte[] bgra = gpu.Download(output.Image, 1)[0];
            for (int x = 0; x < Width; x++)
            {
                Assert.AreEqual(x * 255 / (Width - 1), bgra[(4 * x) + 3], 2.0, $"alpha at {x}");
            }

            output.Lease.Dispose();
        }
    }

    // A frame may show part of its texture: a decoder pads its surfaces, a capture crops a window. What
    // is around the visible part never reaches the output, not even through the chroma filter.
    [TestMethod]
    public void RgbToNv12_ReadsOnlyTheVisiblePart()
    {
        using var gpu = TestGpu.Open();
        byte[] pixels = Picture(PixelFormat.Bgra);
        VideoProcessing processing = new(Nv12Output(gpu));
        Kept whole = Run(gpu, PixelFormat.Bgra, pixels, processing, out _);
        Kept part = RunVisible(
            gpu,
            gpu.Upload(
                DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                _around.Width,
                _around.Height,
                Surrounded(
                    pixels,
                    4,
                    Width,
                    Height,
                    new VideoRect(16, 8, _around.Width, _around.Height)
                )
            ),
            PixelFormat.Bgra,
            processing,
            VideoColor.Srgb
        );

        byte[][] expected = gpu.Download(whole.Image, 2);
        byte[][] actual = gpu.Download(part.Image, 2);
        Assert.AreSequenceEqual(expected[0], actual[0], "luma");
        Assert.AreSequenceEqual(expected[1], actual[1], "chroma");
    }

    [TestMethod]
    public void Nv12ToBgra_ReadsOnlyTheVisiblePart()
    {
        using var gpu = TestGpu.Open();
        Kept nv12 = Run(gpu, PixelFormat.Bgra, Ramp(), new VideoProcessing(Nv12Output(gpu)), out _);
        byte[][] planes = gpu.Download(nv12.Image, 2);
        VideoProcessing processing = new(
            new VideoConstraints([VideoStorageKind.D3D12], [PixelFormat.Bgra], gpu.Adapter)
        );
        VideoStreamDescription description = new(
            VideoStorageKind.D3D12,
            PixelFormat.Nv12,
            new VideoSize(Width, Height),
            gpu.Adapter
        );
        Kept whole = Run(gpu, nv12, description, processing, out _);
        Kept part = RunVisible(
            gpu,
            gpu.Upload(
                DXGI_FORMAT.DXGI_FORMAT_NV12,
                _around.Width,
                _around.Height,
                Surrounded(
                    planes[0],
                    1,
                    Width,
                    Height,
                    new VideoRect(16, 8, _around.Width, _around.Height)
                ),
                Surrounded(
                    planes[1],
                    2,
                    Width / 2,
                    Height / 2,
                    new VideoRect(8, 4, _around.Width / 2, _around.Height / 2)
                )
            ),
            PixelFormat.Nv12,
            processing,
            VideoColor.Bt709
        );

        Assert.AreSequenceEqual(gpu.Download(whole.Image, 1)[0], gpu.Download(part.Image, 1)[0]);
    }

    // A plane placed in a larger one, whose other samples are all at their highest.
    private static byte[] Surrounded(
        byte[] plane,
        int pixel,
        int width,
        int height,
        VideoRect place
    )
    {
        byte[] larger = new byte[place.Width * place.Height * pixel];
        larger.AsSpan().Fill(255);
        for (int y = 0; y < height; y++)
        {
            plane
                .AsSpan(y * width * pixel, width * pixel)
                .CopyTo(larger.AsSpan((((place.Y + y) * place.Width) + place.X) * pixel));
        }

        return larger;
    }

    private static Kept RunVisible(
        TestGpu gpu,
        D3D12Image texture,
        PixelFormat format,
        VideoProcessing processing,
        VideoColor color
    )
    {
        using IVideoProcessor processor = _factory.Create(
            new VideoStreamDescription(
                VideoStorageKind.D3D12,
                format,
                new VideoSize(Width, Height),
                gpu.Adapter
            ),
            processing
        );
        Keeper keeper = new();
        processor.Process(
            new VideoFrame(
                new VideoStorage(texture),
                new VideoFormat(format, _around, new VideoRect(16, 8, Width, Height)),
                MediaTimestamp.Captured(new MediaTime(42)),
                color: color,
                retainer: new NotRetained()
            ),
            keeper
        );
        // ! The test fails here when there is none.
        return keeper.Kept!;
    }

    private static VideoConstraints Nv12Output(TestGpu gpu) =>
        new([VideoStorageKind.D3D12], [PixelFormat.Nv12], gpu.Adapter);

    // Colour ramps in BGRA with an alpha pattern. Chroma sited and filtered the same way down and up
    // returns a linear ramp exactly, so a round trip that shifts or blurs the colour shows here.
    private static byte[] Ramp()
    {
        byte[] pixels = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                int i = ((y * Width) + x) * 4;
                pixels[i] = (byte)(200 - x - y);
                pixels[i + 1] = (byte)(60 + (3 * y));
                pixels[i + 2] = (byte)(40 + (2 * x));
                pixels[i + 3] = (byte)(((x * 37) + (y * 5)) % 256);
            }
        }

        return pixels;
    }

    // Colour blocks of 2x2 pixels with varying alpha: luma and alpha come through exactly, and left-sited
    // chroma takes in the column before each block.
    private static byte[] Picture(PixelFormat format)
    {
        byte[] pixels = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                int bx = x / 2;
                int by = y / 2;
                byte r = (byte)(20 + (bx * 7 % 200));
                byte g = (byte)(30 + (by * 13 % 190));
                byte b = (byte)(40 + ((bx + by) * 11 % 180));
                byte a = (byte)(((bx * 37) + (by * 5)) % 256);
                int i = ((y * Width) + x) * 4;
                (pixels[i], pixels[i + 1], pixels[i + 2]) =
                    format == PixelFormat.Bgra ? (b, g, r) : (r, g, b);
                pixels[i + 3] = a;
            }
        }

        return pixels;
    }

    private static Vector3 Rgb(byte[] pixels, PixelFormat format, int x, int y)
    {
        int i = ((y * Width) + x) * 4;
        return format == PixelFormat.Bgra
            ? new Vector3(pixels[i + 2], pixels[i + 1], pixels[i]) / 255
            : new Vector3(pixels[i], pixels[i + 1], pixels[i + 2]) / 255;
    }

    private static float Apply(Vector4 row, Vector3 rgb) =>
        Vector3.Dot(new Vector3(row.X, row.Y, row.Z), rgb) + row.W;

    private static Kept Run(
        TestGpu gpu,
        PixelFormat format,
        byte[] pixels,
        VideoProcessing processing,
        out VideoProcessorInfo info
    )
    {
        DXGI_FORMAT dxgi =
            format == PixelFormat.Bgra
                ? DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM
                : DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
        D3D12Image texture = gpu.Upload(dxgi, Width, Height, pixels);
        return Run(
            gpu,
            texture,
            format,
            new VideoStreamDescription(
                VideoStorageKind.D3D12,
                format,
                new VideoSize(Width, Height),
                gpu.Adapter
            ),
            processing,
            VideoColor.Srgb,
            out info
        );
    }

    private static Kept Run(
        TestGpu gpu,
        Kept input,
        VideoStreamDescription description,
        VideoProcessing processing,
        out VideoProcessorInfo info
    )
    {
        using IVideoProcessor processor = _factory.Create(description, processing);
        info = processor.Info;
        Keeper keeper = new();
        processor.Process(input.Lease.Frame, keeper);
        _ = gpu;
        // ! The test fails here when there is none.
        return keeper.Kept!;
    }

    private static Kept Run(
        TestGpu gpu,
        D3D12Image texture,
        PixelFormat format,
        VideoStreamDescription description,
        VideoProcessing processing,
        VideoColor color,
        out VideoProcessorInfo info
    )
    {
        using IVideoProcessor processor = _factory.Create(description, processing);
        info = processor.Info;
        Keeper keeper = new();
        processor.Process(
            new VideoFrame(
                new VideoStorage(texture),
                new VideoFormat(format, description.Size.Width, description.Size.Height),
                MediaTimestamp.Captured(new MediaTime(42)),
                color: color,
                retainer: new NotRetained()
            ),
            keeper
        );
        // ! The test fails here when there is none.
        Assert.AreEqual(
            new MediaTime(42),
            keeper.Kept!.Lease.Frame.Timestamp.Time,
            "the timestamp carries through"
        );
        return keeper.Kept;
    }

    // A picture in memory, uploaded and processed on the GPU the output names.
    private static Kept RunFromMemory(
        byte[] pixels,
        VideoProcessing processing,
        out VideoProcessorInfo info
    )
    {
        VideoSize size = new(Width, Height);
        using IVideoProcessor processor = _factory.Create(
            new VideoStreamDescription(VideoStorageKind.Cpu, PixelFormat.Bgra, size),
            processing
        );
        info = processor.Info;
        Keeper keeper = new();
        processor.Process(
            new VideoFrame(
                new CpuImage(PlaneLayout.Packed(PixelFormat.Bgra, size)),
                new VideoFormat(PixelFormat.Bgra, Width, Height),
                MediaTimestamp.Captured(new MediaTime(42)),
                pixels,
                color: VideoColor.Srgb
            ),
            keeper
        );
        // ! The test fails here when there is none.
        return keeper.Kept!;
    }

    // A processed frame kept past its delivery, as a consumer that reads it later would.
    private sealed record Kept(VideoFrameLease Lease)
    {
        public D3D12Image Image =>
            Lease.Frame.Storage.TryGetValue(out D3D12Image image) ? image : default;

        public VideoColor Color => Lease.Frame.Color;
    }

    private sealed class Keeper : IVideoFrameConsumer
    {
        public Kept? Kept { get; private set; }

        public void OnFrame(in VideoFrame frame) => Kept = new Kept(frame.Retain());
    }
}
