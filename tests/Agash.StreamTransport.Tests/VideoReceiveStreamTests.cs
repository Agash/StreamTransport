using System.Buffers;
using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Streams;
using Agash.StreamTransport.Sync;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Agash.StreamTransport.Tests;

[TestClass]
public sealed class VideoReceiveStreamTests
{
    private static readonly VideoCodecFormat _h264 = new(VideoCodecId.H264);

    public TestContext TestContext { get; set; }

    // Opening a hardware decoder takes long enough for a third of a second of frames to arrive.
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task FramesThatCameWhileTheDecoderOpened_AreDecoded()
    {
        const int Frames = 20;
        using Decoders decoders = new(expected: Frames);
        int keyframeRequests = 0;
        await using VideoReceiveStream stream = Create(decoders, () => keyframeRequests++);

        Send(stream, 0, Frames);
        decoders.Open.Set();
        await decoders.Done.WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(0, stream.FramesSkipped);
        Assert.AreEqual(0, keyframeRequests);
    }

    // A network that stalls delivers what it held back at once.
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task BurstOfFrames_IsDecoded()
    {
        const int Frames = 21;
        using Decoders decoders = new(expected: Frames);
        int keyframeRequests = 0;
        await using VideoReceiveStream stream = Create(decoders, () => keyframeRequests++);
        decoders.Open.Set();
        decoders.Decode.Reset();
        Send(stream, 0, 1);
        await decoders.Started.WaitAsync(TestContext.CancellationToken);

        Send(stream, 1, Frames - 1);
        decoders.Decode.Set();
        await decoders.Done.WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(0, stream.FramesSkipped);
        Assert.AreEqual(0, keyframeRequests);
    }

    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task DecoderThatFallsBehind_SkipsToTheNextKeyframe()
    {
        FakeTimeProvider time = new();
        using Decoders decoders = new(expected: 1)
        {
            // Six frames in the half second a backlog may last.
            Decoding = () => time.Advance(TimeSpan.FromMilliseconds(100)),
        };
        TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using VideoReceiveStream stream = Create(decoders, () => asked.TrySetResult(), time);
        decoders.Open.Set();
        decoders.Decode.Reset();
        Send(stream, 0, 1);
        await decoders.Started.WaitAsync(TestContext.CancellationToken);
        Send(stream, 1, 20);
        decoders.Decode.Set();

        await asked.Task.WaitAsync(TestContext.CancellationToken);
        Assert.AreEqual(6, stream.FramesDecoded);
        Assert.AreEqual(15, stream.FramesSkipped);
    }

    // The decoder's pictures are 4x4, of which an alpha half is two wide or tall.
    [TestMethod]
    [DataRow(AlphaLayout.None, 32, 32)]
    [DataRow(AlphaLayout.PackSideBySide, 16, 32)]
    [DataRow(AlphaLayout.PackStacked, 64, 32)]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task SinkWithACanvas_IsGivenPicturesThatFitIt(
        AlphaLayout alpha,
        int width,
        int height
    )
    {
        using Decoders decoders = new(expected: 1);
        decoders.Open.Set();
        Scalers scalers = new();
        CanvasSink sink = new(new VideoSize(64, 32));
        await using VideoReceiveStream stream = Create(
            decoders,
            static () => { },
            sink: sink,
            processors: scalers,
            alpha: alpha
        );

        Send(stream, 0, 1);

        VideoProcessing asked = await scalers.Asked.WaitAsync(TestContext.CancellationToken);
        Assert.AreEqual(new VideoSize(width, height), asked.Size);
        Assert.AreEqual(alpha.Unpacking(), asked.Alpha);
    }

    private static VideoReceiveStream Create(
        Decoders decoders,
        Action requestKeyframe,
        TimeProvider? time = null,
        IVideoSink? sink = null,
        IVideoProcessorFactory? processors = null,
        AlphaLayout alpha = AlphaLayout.None
    )
    {
        StreamTransportMetrics metrics = new(meterFactory: null);
        MediaClock clock = new(time ?? TimeProvider.System);
        return new VideoReceiveStream(
            new VideoReceiveSetup(_h264, alpha, requestKeyframe),
            sink ?? new RecordingVideoSink(target: 1),
            new MediaCodecRegistry([], [decoders], processors is null ? [] : [processors], [], []),
            new Playout(
                new MediaSessionOptions { Playout = PlayoutMode.OnArrival },
                clock,
                NullLogger.Instance,
                metrics
            ),
            clock,
            metrics,
            NullLogger.Instance
        );
    }

    private static void Send(VideoReceiveStream stream, int first, int count)
    {
        for (int i = first; i < first + count; i++)
        {
            stream.OnEncodedFrame(
                new EncodedFrameBuffer(ArrayPool<byte>.Shared.Rent(16), 16),
                keyframe: i == 0,
                capture: null
            );
        }
    }

    private sealed class CanvasSink(VideoSize canvas) : IVideoSink
    {
        public VideoConstraints Constraints { get; } =
            VideoConstraints.Cpu(PixelFormat.Nv12) with
            {
                Canvas = canvas,
            };

        public void OnFrame(in VideoFrame frame) { }
    }

    // Notes the first processing it is asked for and makes nothing of it.
    private sealed class Scalers : IVideoProcessorFactory
    {
        private readonly TaskCompletionSource<VideoProcessing> _asked = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public Task<VideoProcessing> Asked => _asked.Task;

        public int Rank => 0;

        public VideoProcessorInfo? QueryCapabilities(
            VideoStreamDescription input,
            VideoProcessing processing
        )
        {
            _ = _asked.TrySetResult(processing);
            return null;
        }

        public IVideoProcessor Create(VideoStreamDescription input, VideoProcessing processing) =>
            throw new NotSupportedException();
    }

    // One decoder that opens and decodes when it is let.
    private sealed class Decoders(int expected) : IVideoDecoderFactory, IVideoDecoder
    {
        private readonly TaskCompletionSource _started = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private readonly TaskCompletionSource _done = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private int _decoded;

        public ManualResetEventSlim Open { get; } = new();

        public ManualResetEventSlim Decode { get; } = new(initialState: true);

        public Action? Decoding { get; init; }

        public Task Started => _started.Task;

        public Task Done => _done.Task;

        public int Rank => 1;

        public ImmutableArray<VideoCodecFormat> SupportedFormats => [_h264];

        public VideoDecoderInfo Info { get; } =
            new("test", IsHardwareAccelerated: false, VideoConstraints.Cpu(PixelFormat.Nv12));

        public VideoDecoderInfo? QueryCapabilities(
            VideoCodecFormat format,
            VideoConstraints output
        ) => Info;

        public IVideoDecoder Create(VideoCodecFormat format, VideoConstraints output)
        {
            Open.Wait();
            return this;
        }

        void IVideoDecoder.Decode(in EncodedVideoFrame frame, IVideoFrameConsumer consumer)
        {
            _started.TrySetResult();
            Decode.Wait();
            Decoding?.Invoke();
            VideoSize size = new(4, 4);
            consumer.OnFrame(
                new VideoFrame(
                    new CpuImage(PlaneLayout.Packed(PixelFormat.Nv12, size)),
                    new VideoFormat(PixelFormat.Nv12, 4, 4),
                    frame.Timestamp,
                    new byte[24]
                )
            );
            if (++_decoded == expected)
            {
                _done.TrySetResult();
            }
        }

        public void Flush(IVideoFrameConsumer consumer) { }

        public void Dispose() { }
    }
}
