using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Streams;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.Tests;

[TestClass]
public sealed class VideoSendStreamTests
{
    private static readonly VideoCodecFormat _h264 = new(VideoCodecId.H264);

    public TestContext TestContext { get; set; }

    [TestMethod]
    public async Task EncoderFailingBeforeItsFirstFrame_IsReplacedByTheNextBest()
    {
        Encoders broken = new(rank: 9, "broken", failsOnEncode: true);
        Encoders working = new(rank: 1, "working");
        MediaCodecRegistry registry = new([broken, working], [], [], [], []);
        TaskCompletionSource sent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using VideoSendStream stream = new(
            new GradientSource(TimeSpan.FromMilliseconds(10)),
            new VideoSendSetup(_h264, 1_000_000),
            registry,
            new MediaSessionOptions(),
            (in _, _) => sent.TrySetResult(),
            MediaClock.System,
            new StreamTransportMetrics(meterFactory: null),
            NullLogger.Instance
        );
        await sent.Task.WaitAsync(
            TimeSpan.FromSeconds(10),
            TimeProvider.System,
            TestContext.CancellationToken
        );

        Assert.AreEqual(1, broken.Created, "the broken encoder is not tried again");
        Assert.IsGreaterThan(0, stream.FramesSent);
    }

    // A processor drops a frame its consumer cannot take and carries on, so the failure reaches the stream
    // some other way than by its call.
    [TestMethod]
    public async Task EncoderFailingBehindAProcessor_IsReplacedByTheNextBest()
    {
        Encoders broken = new(rank: 9, "broken", failsOnEncode: true, PixelFormat.Bgra);
        Encoders working = new(rank: 1, "working", input: PixelFormat.Bgra);
        TaskCompletionSource sent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using VideoSendStream stream = new(
            new GradientSource(TimeSpan.FromMilliseconds(10)),
            new VideoSendSetup(_h264, 1_000_000),
            new MediaCodecRegistry([broken, working], [], [new Processors()], [], []),
            new MediaSessionOptions(),
            (in _, _) => sent.TrySetResult(),
            MediaClock.System,
            new StreamTransportMetrics(meterFactory: null),
            NullLogger.Instance
        );
        await sent.Task.WaitAsync(
            TimeSpan.FromSeconds(10),
            TimeProvider.System,
            TestContext.CancellationToken
        );

        Assert.AreEqual(1, broken.Created, "the broken encoder is not tried again");
    }

    // A source with several formats to offer gives the one asked for first, and only these keep the alpha
    // that is packed beside the colour.
    [TestMethod]
    [DataRow(AlphaLayout.PackStacked, PixelFormat.Nv12)]
    [DataRow(AlphaLayout.PackSideBySide, PixelFormat.Nv12)]
    public async Task AlphaIsSent_SourceIsAskedOnlyForFormatsWithAlpha(
        AlphaLayout alpha,
        PixelFormat encoderInput
    )
    {
        AskedSource source = new();
        await using VideoSendStream stream = new(
            source,
            new VideoSendSetup(_h264, 1_000_000, alpha),
            new MediaCodecRegistry(
                [new Encoders(rank: 1, "encoder", input: encoderInput)],
                [],
                [],
                [],
                []
            ),
            new MediaSessionOptions(),
            static (in _, _) => { },
            MediaClock.System,
            new StreamTransportMetrics(meterFactory: null),
            NullLogger.Instance
        );

        Assert.IsNotNull(source.Asked);
        Assert.IsNotEmpty(source.Asked.PixelFormats);
        Assert.IsTrue(source.Asked.PixelFormats.All(static f => f.HasAlpha()));
    }

    [TestMethod]
    public async Task NoEncoderLeft_StopsTrying()
    {
        Encoders broken = new(rank: 9, "broken", failsOnEncode: true);
        await using VideoSendStream stream = new(
            new GradientSource(TimeSpan.FromMilliseconds(10)),
            new VideoSendSetup(_h264, 1_000_000),
            new MediaCodecRegistry([broken], [], [], [], []),
            new MediaSessionOptions(),
            static (in _, _) => { },
            MediaClock.System,
            new StreamTransportMetrics(meterFactory: null),
            NullLogger.Instance
        );
        using PeriodicTimer frames = new(TimeSpan.FromMilliseconds(10), TimeProvider.System);
        while (stream.FramesDropped < 5)
        {
            _ = await frames.WaitForNextTickAsync(TestContext.CancellationToken);
        }

        Assert.AreEqual(1, broken.Created);
        Assert.AreEqual(0, stream.FramesSent);
    }

    // While there is no path nothing is encoded, and what a receiver gets first afterwards is a keyframe.
    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task SetBitrate_Zero_StopsEncoding_AndAKeyframeStartsAgain()
    {
        var sent = System.Threading.Channels.Channel.CreateUnbounded<bool>();
        await using VideoSendStream stream = new(
            new GradientSource(TimeSpan.FromMilliseconds(10)),
            new VideoSendSetup(_h264, 1_000_000),
            new MediaCodecRegistry([new Encoders(rank: 1, "encoder")], [], [], [], []),
            new MediaSessionOptions(),
            (in frame, _) => sent.Writer.TryWrite(frame.Keyframe),
            MediaClock.System,
            new StreamTransportMetrics(meterFactory: null),
            NullLogger.Instance
        );
        Assert.IsTrue(await sent.Reader.ReadAsync(TestContext.CancellationToken));
        Assert.IsFalse(await sent.Reader.ReadAsync(TestContext.CancellationToken));

        stream.SetBitrate(0);
        using PeriodicTimer source = new(TimeSpan.FromMilliseconds(100), TimeProvider.System);

        // A frame may be in the encoder when the rate goes.
        _ = await source.WaitForNextTickAsync(TestContext.CancellationToken);
        while (sent.Reader.TryRead(out _))
        {
            // What was sent before the rate went.
        }

        int before = stream.FramesSent;
        _ = await source.WaitForNextTickAsync(TestContext.CancellationToken);
        Assert.AreEqual(before, stream.FramesSent);

        stream.SetBitrate(1_000_000);
        Assert.IsTrue(await sent.Reader.ReadAsync(TestContext.CancellationToken));
    }

    private sealed class AskedSource : IVideoSource
    {
        public VideoConstraints? Asked { get; private set; }

        public IDisposable Connect(IVideoFrameConsumer consumer, VideoConstraints constraints)
        {
            Asked = constraints;
            return new CancellationTokenSource();
        }
    }

    private sealed class Processors : IVideoProcessorFactory
    {
        public int Rank => 1;

        public VideoProcessorInfo? QueryCapabilities(
            VideoStreamDescription input,
            VideoProcessing processing
        ) => new("passing", IsHardwareAccelerated: false, input);

        public IVideoProcessor Create(VideoStreamDescription input, VideoProcessing processing) =>
            new Processor(new VideoProcessorInfo("passing", IsHardwareAccelerated: false, input));
    }

    private sealed class Processor(VideoProcessorInfo info) : IVideoProcessor
    {
        public VideoProcessorInfo Info => info;

        public void Process(in VideoFrame frame, IVideoFrameConsumer consumer)
        {
            try
            {
                consumer.OnFrame(in frame);
            }
            catch (NotSupportedException)
            {
                // Deliberately ignored: this is how the platforms' processors treat their consumer.
            }
        }

        public void Dispose() { }
    }

    private sealed class Encoders(
        int rank,
        string name,
        bool failsOnEncode = false,
        PixelFormat input = PixelFormat.I420
    ) : IVideoEncoderFactory
    {
        private readonly VideoEncoderInfo _info = new(
            name,
            IsHardwareAccelerated: false,
            VideoConstraints.Cpu(input),
            2,
            2,
            new VideoSize(4096, 4096),
            RateChange.InPlace
        );

        public int Created { get; private set; }

        public int Rank => rank;

        public ImmutableArray<VideoCodecFormat> SupportedFormats => [_h264];

        public VideoEncoderInfo? QueryCapabilities(VideoCodecFormat format, GpuIdentity? device) =>
            format.Codec == _h264.Codec ? _info : null;

        public IVideoEncoder Create(VideoEncoderConfiguration configuration, GpuIdentity? device)
        {
            Created++;
            return new Encoder(_info, failsOnEncode);
        }
    }

    // Emits one IDR NAL per frame, or refuses the first frame the way a driver refuses at open.
    private sealed class Encoder(VideoEncoderInfo info, bool failsOnEncode) : IVideoEncoder
    {
        private static readonly byte[] _idr = [0, 0, 0, 1, 0x65, 0x88, 0x84, 0x00];

        public VideoEncoderInfo Info => info;

        public void Encode(
            in VideoFrame frame,
            in EncodeRequest request,
            IEncodedVideoConsumer consumer
        )
        {
            if (failsOnEncode)
            {
                throw new NotSupportedException("No supported profiles for given format.");
            }

            consumer.OnEncoded(
                new EncodedVideoFrame(_idr, VideoCodecId.H264, request.Keyframe, frame.Timestamp)
            );
        }

        public void Reconfigure(in RateTarget target) { }

        public void Flush(IEncodedVideoConsumer consumer) { }

        public void Dispose() { }
    }
}
