using Agash.StreamTransport.Media;
using Microsoft.Extensions.DependencyInjection;

namespace Agash.StreamTransport.Tests;

// What a session leaves behind when it is closed around the moment it connects.
[TestClass]
public sealed class MediaSessionCloseTests(TestContext context)
{
    private static readonly VideoCodecFormat _h264 = new(VideoCodecId.H264);

    private static readonly NegotiatedMedia _agreed = new(
        new NegotiatedVideo(_h264, _h264, AlphaLayout.None),
        Audio: null
    );

    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task Dispose_WhileConnecting_LeavesNoSourceConnected()
    {
        // The peer's answer is applied as the session closes, so the transport reports it all the same.
        TaskCompletionSource<NegotiatedMedia> answer = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        ScriptedTransports transports = new((_, _) => answer.Task);
        CountingSource source = new();
        await using ServiceProvider services = Services(transports);
        await using LoopbackSignaling signaling = new();
        IMediaSession session = Create(services, signaling, source);
        await session.StartAsync(context.CancellationToken);

        // A session that did not wait for its transport would be closed by now, and build its streams afterwards.
        Task closing = session.DisposeAsync().AsTask();
        await Assert.ThrowsExactlyAsync<TimeoutException>(() =>
            closing.WaitAsync(
                TimeSpan.FromMilliseconds(500),
                TimeProvider.System,
                context.CancellationToken
            )
        );
        answer.SetResult(_agreed);
        await closing;

        Assert.AreEqual(0, source.Connected, "a stream outlived its session");
        Assert.AreEqual(1, transports.Closed);
        await Assert.ThrowsAsync<OperationCanceledException>(() => session.Connected);
    }

    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task Dispose_OnceConnected_DisconnectsTheSource()
    {
        ScriptedTransports transports = new((_, _) => Task.FromResult(_agreed));
        CountingSource source = new();
        await using ServiceProvider services = Services(transports);
        await using LoopbackSignaling signaling = new();
        IMediaSession session = Create(services, signaling, source);
        await session.StartAsync(context.CancellationToken);
        await session.Connected;
        Assert.AreEqual(1, source.Connected);

        await session.DisposeAsync();

        Assert.AreEqual(0, source.Connected);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() =>
            session.StartAsync(context.CancellationToken)
        );
    }

    private static ServiceProvider Services(IMediaTransportFactory transports)
    {
        ServiceCollection services = new();
        services.AddSingleton(transports);
        services.AddStreamTransport().AddFFmpegCodecs();
        return services.BuildServiceProvider();
    }

    private static IMediaSession Create(
        ServiceProvider services,
        ISignalingChannel signaling,
        IVideoSource source
    ) =>
        services
            .GetRequiredService<IMediaSessionFactory>()
            .Create(
                signaling,
                MediaSessionRole.Offerer,
                new MediaEndpoints { VideoSource = source },
                new MediaSessionOptions()
            );

    private sealed class CountingSource : IVideoSource
    {
        private int _connected;

        public int Connected => Volatile.Read(ref _connected);

        public IDisposable Connect(IVideoFrameConsumer consumer, VideoConstraints constraints)
        {
            _ = Interlocked.Increment(ref _connected);
            return new Connection(this);
        }

        private sealed class Connection(CountingSource source) : IDisposable
        {
            public void Dispose() => _ = Interlocked.Decrement(ref source._connected);
        }
    }
}
