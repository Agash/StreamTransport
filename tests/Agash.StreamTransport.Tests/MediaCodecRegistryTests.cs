using System.Collections.Immutable;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Tests;

[TestClass]
public sealed class MediaCodecRegistryTests
{
    private static readonly VideoCodecFormat _vp9 = new(new VideoCodecId("VP9"));

    [TestMethod]
    public void TryCreateVideoEncoder_PicksTheHighestRankThatCanDoIt()
    {
        FakeEncoders low = new(rank: 1, "low");
        FakeEncoders high = new(rank: 9, "high");
        FakeEncoders cannot = new(rank: 20, "cannot", supports: false);
        MediaCodecRegistry registry = Registry(encoders: [low, cannot, high]);

        Assert.AreEqual("high", CreateEncoder(registry));
        // ! The test fails here when there is none.
        Assert.AreEqual("high", registry.QueryVideoEncoder(_vp9, device: null)!.ImplementationName);
        Assert.IsTrue(registry.CanEncode(_vp9.Codec));
        Assert.IsFalse(registry.CanDecode(_vp9.Codec));
    }

    // An encoder that changes rate while running beats a higher-ranked one that must reopen for each
    // change, among encoders that take GPU frames; GPU input still comes first.
    [TestMethod]
    public void QueryVideoEncoder_PrefersOneThatChangesRateInPlace_AfterGpuInput()
    {
        FakeEncoders reopens = new(
            rank: 9,
            "reopens",
            storage: VideoStorageKind.D3D12,
            reconfigurable: false
        );
        FakeEncoders inPlace = new(rank: 5, "in-place", storage: VideoStorageKind.D3D11);
        FakeEncoders memoryOnly = new(rank: 20, "memory-only");

        // ! The test fails here when there is none.
        Assert.AreEqual(
            "in-place",
            Registry(encoders: [reopens, inPlace, memoryOnly])
                .QueryVideoEncoder(_vp9, device: null)!
                .ImplementationName
        );
        // ! The test fails here when there is none.
        Assert.AreEqual(
            "reopens",
            Registry(encoders: [reopens, memoryOnly])
                .QueryVideoEncoder(_vp9, device: null)!
                .ImplementationName,
            "a memory-only encoder does not win for changing rate in place"
        );
    }

    [TestMethod]
    public void TryCreateVideoEncoder_FallsBackWhenTheBestFailsToOpen()
    {
        FakeEncoders broken = new(rank: 9, "broken", throws: true);
        FakeEncoders working = new(rank: 1, "working");
        MediaCodecRegistry registry = Registry(encoders: [broken, working]);

        Assert.AreEqual("working", CreateEncoder(registry));
        Assert.AreEqual(1, broken.Attempts);
    }

    [TestMethod]
    public void Refused_ArePassedOverByQueryAndCreate()
    {
        FakeEncoders best = new(rank: 9, "best");
        FakeEncoders next = new(rank: 1, "next");
        MediaCodecRegistry registry = Registry(encoders: [best, next]);
        HashSet<string> refused = ["best"];

        // ! The test fails here when there is none.
        Assert.AreEqual(
            "next",
            registry.QueryVideoEncoder(_vp9, device: null, refused)!.ImplementationName
        );
        Assert.AreEqual("next", CreateEncoder(registry, refused));
        Assert.AreEqual(0, best.Attempts);
        Assert.IsNull(
            registry.QueryVideoEncoder(_vp9, device: null, new HashSet<string> { "best", "next" })
        );
    }

    [TestMethod]
    public void TryCreateVideoDecoder_PrefersTheConsumersFirstStorageOverRank()
    {
        FakeDecoders memory = new(rank: 100, "memory", VideoStorageKind.Cpu);
        FakeDecoders shared = new(rank: 90, "shared", VideoStorageKind.DmaBuf);
        MediaCodecRegistry registry = new([], [memory, shared], [], [], []);
        VideoConstraints sink = new(
            [VideoStorageKind.DmaBuf, VideoStorageKind.Cpu],
            [PixelFormat.Nv12]
        );

        Assert.AreEqual("shared", CreateDecoder(registry, sink));
        Assert.AreEqual("memory", CreateDecoder(registry, VideoConstraints.Cpu(PixelFormat.Nv12)));
    }

    [TestMethod]
    public void Encoders_ThatTakeGpuFrames_ComeBeforeHigherRankedMemoryOnes()
    {
        FakeEncoders memory = new(rank: 100, "memory");
        FakeEncoders gpu = new(rank: 90, "gpu", storage: VideoStorageKind.DmaBuf);
        MediaCodecRegistry registry = Registry(encoders: [memory, gpu]);

        // ! The test fails here when there is none.
        Assert.AreEqual("gpu", registry.QueryVideoEncoder(_vp9, device: null)!.ImplementationName);
        Assert.AreEqual("gpu", CreateEncoder(registry));
    }

    [TestMethod]
    public void TryCreateVideoEncoder_NothingCanDoIt_ReturnsFalse()
    {
        MediaCodecRegistry registry = Registry(
            encoders: [new FakeEncoders(1, "no", supports: false)]
        );

        Assert.IsNull(CreateEncoder(registry));
    }

    [TestMethod]
    public void TryCreateVideoProcessor_UnpackingToAnotherSize_UnpacksFirstAndScalesThen()
    {
        StepProcessors unpacker = new(static p => p.Alpha != AlphaLayout.None && p.Size is null);
        StepProcessors scaler = new(static p => p.Alpha == AlphaLayout.None && p.Size is not null);
        MediaCodecRegistry registry = new([], [], [unpacker, scaler], [], []);
        VideoSize wanted = new(64, 32);

        bool created = registry.TryCreateVideoProcessor(
            new VideoStreamDescription(
                VideoStorageKind.Cpu,
                PixelFormat.Nv12,
                new VideoSize(32, 8)
            ),
            new VideoProcessing(
                VideoConstraints.Cpu(PixelFormat.Nv12),
                wanted,
                Alpha: AlphaLayout.UnpackSideBySide
            ),
            out IVideoProcessor? processor
        );

        Assert.IsTrue(created);
        // ! Asserted above.
        processor!.Dispose();
        Assert.HasCount(1, unpacker.Made);
        Assert.AreEqual(wanted, scaler.Made.Single().Size);
    }

    [TestMethod]
    public void Options_Profiles_ExpandToTheirSettings()
    {
        var irl = MediaSessionOptions.For(MediaProfile.IrlContribution);
        Assert.IsTrue(irl.Transport.ForwardErrorCorrection);
        Assert.AreEqual(PlayoutMode.Synced, irl.Playout);
        Assert.AreEqual(EncodeTuning.LossResilient, irl.VideoTuning);
        Assert.AreEqual(VideoCodecId.H265, irl.VideoCodecs[0]);

        Assert.AreEqual(
            AlphaLayout.Layer,
            MediaSessionOptions.For(MediaProfile.AvatarTransparent).Alpha
        );
        Assert.AreEqual(
            EncodeTuning.ScreenContent,
            MediaSessionOptions.For(MediaProfile.ScreenShare).VideoTuning
        );
        Assert.AreEqual(PlayoutMode.Synced, new MediaSessionOptions().Playout);
    }

    // The implementation the registry opened, or null when it opened none.
    private static string? CreateEncoder(
        MediaCodecRegistry registry,
        IReadOnlySet<string>? refused = null
    )
    {
        if (
            !registry.TryCreateVideoEncoder(
                Configuration(),
                device: null,
                out IVideoEncoder? encoder,
                refused
            )
        )
        {
            Assert.IsNull(encoder);
            return null;
        }

        using (encoder)
        {
            return encoder.Info.ImplementationName;
        }
    }

    private static string? CreateDecoder(MediaCodecRegistry registry, VideoConstraints sink)
    {
        if (!registry.TryCreateVideoDecoder(_vp9, sink, out IVideoDecoder? decoder))
        {
            return null;
        }

        using (decoder)
        {
            return decoder.Info.ImplementationName;
        }
    }

    private static VideoEncoderConfiguration Configuration() =>
        new(_vp9, new VideoSize(64, 64), new RateTarget(1_000_000, 30));

    private static MediaCodecRegistry Registry(IEnumerable<IVideoEncoderFactory> encoders) =>
        new(encoders, [], [], [], []);

    private sealed class FakeEncoders(
        int rank,
        string name,
        bool supports = true,
        bool throws = false,
        VideoStorageKind? storage = null,
        bool reconfigurable = true
    ) : IVideoEncoderFactory
    {
        private readonly VideoEncoderInfo _info = new(
            name,
            IsHardwareAccelerated: false,
            storage is { } gpu
                ? new VideoConstraints([gpu, VideoStorageKind.Cpu], [PixelFormat.I420])
                : VideoConstraints.Cpu(PixelFormat.I420),
            2,
            2,
            new VideoSize(4096, 4096),
            reconfigurable ? RateChange.InPlace : RateChange.Reopen
        );

        public int Attempts { get; private set; }

        public int Rank => rank;

        public ImmutableArray<VideoCodecFormat> SupportedFormats => supports ? [_vp9] : [];

        public VideoEncoderInfo? QueryCapabilities(VideoCodecFormat format, GpuIdentity? device) =>
            supports && format.Codec == _vp9.Codec ? _info : null;

        public IVideoEncoder Create(VideoEncoderConfiguration configuration, GpuIdentity? device)
        {
            Attempts++;
            return throws
                ? throw new InvalidOperationException("The driver refused.")
                : new Encoder(_info);
        }
    }

    // Makes only the steps it is told to do.
    private sealed class StepProcessors(Predicate<VideoProcessing> does) : IVideoProcessorFactory
    {
        public List<VideoProcessing> Made { get; } = [];

        public int Rank => 0;

        public VideoProcessorInfo? QueryCapabilities(
            VideoStreamDescription input,
            VideoProcessing processing
        ) =>
            does(processing)
                ? new VideoProcessorInfo(
                    "step",
                    IsHardwareAccelerated: false,
                    input with
                    {
                        PixelFormat = processing.Output.PixelFormats[0],
                        Size = processing.Size ?? processing.Alpha.ColourSize(input.Size),
                    }
                )
                : null;

        public IVideoProcessor Create(VideoStreamDescription input, VideoProcessing processing)
        {
            Made.Add(processing);
            // ! Only what it does is asked of it.
            return new Step(QueryCapabilities(input, processing)!);
        }

        private sealed class Step(VideoProcessorInfo info) : IVideoProcessor
        {
            public VideoProcessorInfo Info => info;

            public void Process(in VideoFrame frame, IVideoFrameConsumer consumer) =>
                throw new NotSupportedException();

            public void Dispose() { }
        }
    }

    // Decodes into one storage, and declines a consumer that does not take it.
    private sealed class FakeDecoders(int rank, string name, VideoStorageKind storage)
        : IVideoDecoderFactory
    {
        public int Rank => rank;

        public ImmutableArray<VideoCodecFormat> SupportedFormats => [_vp9];

        public VideoDecoderInfo? QueryCapabilities(
            VideoCodecFormat format,
            VideoConstraints output
        ) =>
            output.Storages.Contains(storage)
                ? new VideoDecoderInfo(
                    name,
                    IsHardwareAccelerated: false,
                    new([storage], [PixelFormat.Nv12])
                )
                : null;

        // ! The test fails here when there is none.
        public IVideoDecoder Create(VideoCodecFormat format, VideoConstraints output) =>
            new Decoder(QueryCapabilities(format, output)!);
    }

    private sealed class Decoder(VideoDecoderInfo info) : IVideoDecoder
    {
        public VideoDecoderInfo Info => info;

        public void Decode(in EncodedVideoFrame frame, IVideoFrameConsumer consumer) { }

        public void Flush(IVideoFrameConsumer consumer) { }

        public void Dispose() { }
    }

    private sealed class Encoder(VideoEncoderInfo info) : IVideoEncoder
    {
        public VideoEncoderInfo Info => info;

        public void Encode(
            in VideoFrame frame,
            in EncodeRequest request,
            IEncodedVideoConsumer consumer
        ) { }

        public void Reconfigure(in RateTarget target) { }

        public void Flush(IEncodedVideoConsumer consumer) { }

        public void Dispose() { }
    }
}
