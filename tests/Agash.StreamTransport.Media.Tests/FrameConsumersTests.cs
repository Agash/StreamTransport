using System.Collections.Immutable;

namespace Agash.StreamTransport.Media.Tests;

[TestClass]
public sealed class FrameConsumersTests(TestContext context)
{
    private static readonly VideoConstraints _nv12 = VideoConstraints.Cpu(PixelFormat.Nv12);

    [TestMethod]
    public void Run_IsToldWhatIsConnected()
    {
        List<int> runs = [];
        using VideoConsumers consumers = new(wanted => runs.Add(wanted.Length), Rethrow);
        IDisposable first = consumers.Connect(new Consumer(), _nv12);
        IDisposable second = consumers.Connect(new Consumer(), _nv12);

        first.Dispose();
        first.Dispose();
        second.Dispose();

        Assert.AreSequenceEqual([1, 2, 1, 0], runs);
    }

    [TestMethod]
    public void Connect_SourceDoesNotStart_LeavesNoConsumer()
    {
        ImmutableArray<VideoConstraints> last = [_nv12];
        using VideoConsumers consumers = new(
            wanted =>
            {
                last = wanted;
                if (!wanted.IsEmpty)
                {
                    throw new IOException("No camera.");
                }
            },
            Rethrow
        );
        Consumer consumer = new();

        Assert.ThrowsExactly<IOException>(() => consumers.Connect(consumer, _nv12));

        Deliver(consumers);
        Assert.IsEmpty(last);
        Assert.AreEqual(0, consumer.Frames);
    }

    [TestMethod]
    public void Deliver_ConsumerFails_ReachesTheOthers()
    {
        List<Exception> failures = [];
        using VideoConsumers consumers = new(static _ => { }, failures.Add);
        Consumer other = new();
        _ = consumers.Connect(new Consumer(() => throw new IOException("Broken.")), _nv12);
        _ = consumers.Connect(other, _nv12);

        Deliver(consumers);

        Assert.AreEqual(1, other.Frames);
        Assert.IsInstanceOfType<IOException>(Assert.ContainsSingle(failures));
    }

    [TestMethod]
    public void Connect_SameConsumerTwice_IsTwoConnections()
    {
        using VideoConsumers consumers = new(static _ => { }, Rethrow);
        Consumer consumer = new();
        IDisposable first = consumers.Connect(consumer, _nv12);
        _ = consumers.Connect(consumer, _nv12);

        first.Dispose();
        Deliver(consumers);

        Assert.AreEqual(1, consumer.Frames);
    }

    // A source's thread is waited for when it stops, so it must not be the one that stops it.
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task Disconnect_InsideTheCall_StopsTheSourceOnAnotherThread()
    {
        TaskCompletionSource<Thread> stopped = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        Thread? source = null;
        using ManualResetEventSlim ready = new();
        IDisposable? connection = null;
        using VideoConsumers consumers = new(
            wanted =>
            {
                if (wanted.IsEmpty)
                {
                    // ! Set before the frame that reads it is delivered.
                    source!.Join();
                    stopped.TrySetResult(Thread.CurrentThread);
                }
            },
            Rethrow
        );
        // ! Set before the frame that reads it is delivered.
        Consumer consumer = new(() => connection!.Dispose());
        connection = consumers.Connect(consumer, _nv12);
        source = new Thread(() =>
        {
            ready.Wait(context.CancellationToken);
            Deliver(consumers);
            Deliver(consumers);
        });
        source.Start();
        ready.Set();

        Thread by = await stopped.Task.WaitAsync(context.CancellationToken);

        Assert.AreNotSame(source, by);
        Assert.AreEqual(1, consumer.Frames);
    }

    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task Disconnect_WaitsForTheCallItsConsumerIsIn()
    {
        using ManualResetEventSlim entered = new();
        using ManualResetEventSlim leave = new();
        using VideoConsumers consumers = new(static _ => { }, Rethrow);
        IDisposable connection = consumers.Connect(
            new Consumer(() =>
            {
                entered.Set();
                leave.Wait(context.CancellationToken);
            }),
            _nv12
        );
        var delivering = Task.Run(() => Deliver(consumers), context.CancellationToken);
        entered.Wait(context.CancellationToken);

        var disconnecting = Task.Run(connection.Dispose, context.CancellationToken);
        Task first = await Task.WhenAny(
            disconnecting,
            Task.Delay(
                TimeSpan.FromMilliseconds(200),
                TimeProvider.System,
                context.CancellationToken
            )
        );

        Assert.AreNotSame(disconnecting, first, "the consumer was still being called");
        leave.Set();
        await Task.WhenAll(delivering, disconnecting).WaitAsync(context.CancellationToken);
    }

    [TestMethod]
    public void Dispose_StopsThenClosesOnce()
    {
        List<string> calls = [];
        VideoConsumers consumers = new(
            wanted => calls.Add(wanted.IsEmpty ? "stop" : "run"),
            Rethrow,
            () => calls.Add("close")
        );
        IDisposable connection = consumers.Connect(new Consumer(), _nv12);

        consumers.Dispose();
        consumers.Dispose();
        connection.Dispose();

        Assert.AreSequenceEqual(["run", "stop", "close"], calls);
        Assert.ThrowsExactly<ObjectDisposedException>(() =>
            consumers.Connect(new Consumer(), _nv12)
        );
    }

    private static void Rethrow(Exception exception) =>
        Assert.Fail($"Nothing should fail here: {exception}");

    private static void Deliver(VideoConsumers consumers)
    {
        VideoFrame frame = new(
            new CpuImage(PlaneLayout.Packed(PixelFormat.Nv12, new VideoSize(2, 2))),
            new VideoFormat(PixelFormat.Nv12, 2, 2),
            MediaTimestamp.Captured(default),
            new byte[6]
        );
        consumers.Deliver(in frame);
    }

    private sealed class Consumer(Action? called = null) : IVideoFrameConsumer
    {
        public int Frames { get; private set; }

        public void OnFrame(in VideoFrame frame)
        {
            Frames++;
            called?.Invoke();
        }
    }
}
