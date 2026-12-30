using System.Buffers;
using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Sessions;
using Agash.StreamTransport.Streams;
using Agash.StreamTransport.Sync;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Agash.StreamTransport.Tests;

[TestClass]
public sealed class VideoReceiveStreamTests
{
    private static readonly VideoCodecFormat H264 = new(VideoCodecId.H264);

    public TestContext TestContext { get; set; } = null!;

    // Opening a hardware decoder takes long enough for a third of a second of frames to arrive.
    [TestMethod]
    [Timeout(30_000)]
    public async Task FramesThatCameWhileTheDecoderOpened_AreDecoded()
    {
        const int frames = 20;
        using Decoders decoders = new(expected: frames);
        int keyframeRequests = 0;
        await using VideoReceiveStream stream = Create(decoders, () => keyframeRequests++);

        Send(stream, 0, frames);
        decoders.Open.Set();
        await decoders.Done.WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(0, stream.FramesSkipped);
        Assert.AreEqual(0, keyframeRequests);
    }

    // A network that stalls delivers what it held back at once.
    [TestMethod]
    [Timeout(30_000)]
    public async Task BurstOfFrames_IsDecoded()
    {
        const int frames = 21;
        using Decoders decoders = new(expected: frames);
        int keyframeRequests = 0;
        await using VideoReceiveStream stream = Create(decoders, () => keyframeRequests++);
        decoders.Open.Set();
        decoders.Decode.Reset();
        Send(stream, 0, 1);
        await decoders.Started.WaitAsync(TestContext.CancellationToken);

        Send(stream, 1, frames - 1);
        decoders.Decode.Set();
        await decoders.Done.WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(0, stream.FramesSkipped);
        Assert.AreEqual(0, keyframeRequests);
    }

    [TestMethod]
    [Timeout(30_000)]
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

    private static VideoReceiveStream Create(
        Decoders decoders,
        Action requestKeyframe,
        TimeProvider? time = null
    )
    {
        StreamTransportMetrics metrics = new(meterFactory: null);
        MediaClock clock = new(time ?? TimeProvider.System);
        return new VideoReceiveStream(
            new VideoReceiveSetup(H264, AlphaLayout.None, requestKeyframe),
            new RecordingVideoSink(target: 1),
            new MediaCodecRegistry([], [decoders], [], [], []),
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

        public ImmutableArray<VideoCodecFormat> SupportedFormats => [H264];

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
            if (++_decoded == expected)
            {
                _done.TrySetResult();
            }
        }

        public void Flush(IVideoFrameConsumer consumer) { }

        public void Dispose() { }
    }
}
