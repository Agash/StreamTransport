using System.Threading.Channels;
using Agash.StreamTransport.Signaling;

namespace Agash.StreamTransport.Tests;

/// <summary>
/// Exercises the generic peer-control channel at the <see cref="RoomClient"/> level over an in-memory
/// duplex transport driven directly by a <see cref="SignalingRouter"/> - no sockets. This proves the channel
/// end to end on the client side AND the "bring your own transport" path a host uses to
/// run the room protocol over an existing SignalR hub instead of a WebSocket.
/// </summary>
[TestClass]
public sealed class RoomClientControlTests
{
    private static readonly RoomCode _room = new("ctrlroom");

    [TestMethod]
    public async Task ControlMessage_RoundTripsThroughRouter_WithFromStamped()
    {
        var router = new SignalingRouter();
        await using var pubLink = new InMemoryClientLink(router);
        await using var subLink = new InMemoryClientLink(router);

        await using RoomClient publisher = await RoomClient.JoinAsync(
            pubLink,
            _room,
            PeerRole.Publisher,
            TestContext.CancellationToken
        );
        await using RoomClient subscriber = await RoomClient.JoinAsync(
            subLink,
            _room,
            PeerRole.Subscriber,
            TestContext.CancellationToken
        );

        var received = new TaskCompletionSource<PeerControlMessage>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        subscriber.ControlReceived += (_, m) => received.TrySetResult(m);

        await publisher.SendControlAsync(
            "stream.alpha",
            "1",
            subscriber.Self,
            TestContext.CancellationToken
        );

        PeerControlMessage got = await received.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TimeProvider.System,
            TestContext.CancellationToken
        );
        Assert.AreEqual("stream.alpha", got.Topic);
        Assert.AreEqual("1", got.Payload);
        Assert.AreEqual(
            publisher.Self,
            got.From,
            "the router stamps From from the sending session."
        );
    }

    [TestMethod]
    public async Task Router_ReportsRoomsPeersAndRoutedMessages()
    {
        using MeterRecorder meters = new();
        var router = new SignalingRouter(meterFactory: meters);
        await using (var pubLink = new InMemoryClientLink(router))
        await using (var subLink = new InMemoryClientLink(router))
        {
            await using RoomClient publisher = await RoomClient.JoinAsync(
                pubLink,
                _room,
                PeerRole.Publisher,
                TestContext.CancellationToken
            );
            await using RoomClient subscriber = await RoomClient.JoinAsync(
                subLink,
                _room,
                PeerRole.Subscriber,
                TestContext.CancellationToken
            );
            var received = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            subscriber.ControlReceived += (_, _) => received.TrySetResult();

            await publisher.SendControlAsync(
                "stream.alpha",
                "1",
                subscriber.Self,
                TestContext.CancellationToken
            );
            await received.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TimeProvider.System,
                TestContext.CancellationToken
            );

            Assert.AreEqual(1, meters.Sum("streamtransport.signaling.rooms.active"));
            Assert.AreEqual(2, meters.Sum("streamtransport.signaling.peers.active"));
            Assert.AreEqual(1, meters.Sum("streamtransport.signaling.messages.routed", "control"));
        }

        Assert.AreEqual(0, meters.Sum("streamtransport.signaling.peers.active"), "both peers left");
        Assert.AreEqual(
            0,
            meters.Sum("streamtransport.signaling.rooms.active"),
            "the room closed with them"
        );
    }

    [TestMethod]
    public async Task ControlMessage_WithoutTarget_FansOutToOtherPeers()
    {
        var router = new SignalingRouter();
        await using var pubLink = new InMemoryClientLink(router);
        await using var subLink = new InMemoryClientLink(router);

        await using RoomClient publisher = await RoomClient.JoinAsync(
            pubLink,
            _room,
            PeerRole.Publisher,
            TestContext.CancellationToken
        );
        await using RoomClient subscriber = await RoomClient.JoinAsync(
            subLink,
            _room,
            PeerRole.Subscriber,
            TestContext.CancellationToken
        );

        var received = new TaskCompletionSource<PeerControlMessage>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        subscriber.ControlReceived += (_, m) => received.TrySetResult(m);

        await publisher.SendControlAsync(
            "room.note",
            "hi",
            to: null,
            TestContext.CancellationToken
        ); // unaddressed -> fan out to the room.

        PeerControlMessage got = await received.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TimeProvider.System,
            TestContext.CancellationToken
        );
        Assert.AreEqual("room.note", got.Topic);
        Assert.AreEqual(publisher.Self, got.From);
    }

    /// <summary>
    /// A sockets-free <see cref="IDuplexSignalingTransport"/> that drives a router session directly: the
    /// client's outbound messages go straight to <see cref="ISignalingSession.ReceiveAsync"/>, and the
    /// router's outbound messages (via the per-peer <see cref="ISignalingPeerTransport"/>) are read
    /// from <see cref="ReceiveAsync"/>.
    /// </summary>
    private sealed class InMemoryClientLink : IDuplexSignalingTransport
    {
        private readonly ISignalingSession _session;
        private readonly Channel<SignalingMessage> _inbound =
            Channel.CreateUnbounded<SignalingMessage>();

        public InMemoryClientLink(SignalingRouter router) =>
            _session = router.Connect(new RouterSink(this));

        // Client -> router.
        public ValueTask SendAsync(
            SignalingMessage message,
            CancellationToken cancellationToken = default
        ) => _session.ReceiveAsync(message, cancellationToken);

        public IAsyncEnumerable<SignalingMessage> ReceiveAsync(
            CancellationToken cancellationToken = default
        ) => _inbound.Reader.ReadAllAsync(cancellationToken);

        public ValueTask DisposeAsync() => _session.DisposeAsync();

        // Router -> client.
        private sealed class RouterSink(InMemoryClientLink link) : ISignalingPeerTransport
        {
            public ValueTask SendAsync(
                SignalingMessage message,
                CancellationToken cancellationToken = default
            )
            {
                _ = link._inbound.Writer.TryWrite(message);
                return ValueTask.CompletedTask;
            }
        }
    }

    public TestContext TestContext { get; set; }
}
