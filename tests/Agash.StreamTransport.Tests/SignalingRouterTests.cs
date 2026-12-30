using Agash.StreamTransport.Signaling;
using Microsoft.Extensions.Time.Testing;

namespace Agash.StreamTransport.Tests;

[TestClass]
public sealed class SignalingRouterTests
{
    private static readonly RoomCode _room = new("room42");

    [TestMethod]
    public async Task Publisher_JoiningUnknownRoom_CreatesItAndIsWelcomed()
    {
        var router = new SignalingRouter();
        var transport = new CapturingTransport();
        await using ISignalingSession session = router.Connect(transport);

        await session.ReceiveAsync(
            new HelloMessage(SignalingProtocol.Version, PeerRole.Publisher, _room),
            TestContext.CancellationToken
        );

        WelcomeMessage welcome = transport.Single<WelcomeMessage>();
        Assert.AreEqual(_room, welcome.RoomState.Code);
        Assert.AreEqual(welcome.PeerId, session.PeerId);
        Assert.IsEmpty(
            welcome.RoomState.Peers,
            "the publisher is the only peer and is not listed to itself."
        );
    }

    [TestMethod]
    public async Task Subscriber_JoiningUnknownRoom_IsRejected()
    {
        var router = new SignalingRouter();
        var transport = new CapturingTransport();
        await using ISignalingSession session = router.Connect(transport);

        await session.ReceiveAsync(
            new HelloMessage(SignalingProtocol.Version, PeerRole.Subscriber, _room),
            TestContext.CancellationToken
        );

        SignalingErrorMessage error = transport.Single<SignalingErrorMessage>();
        Assert.AreEqual(SignalingErrorCode.RoomNotFound, error.Code);
        Assert.IsNull(session.PeerId);
    }

    [TestMethod]
    public async Task VersionMismatch_IsRejected()
    {
        var router = new SignalingRouter();
        var transport = new CapturingTransport();
        await using ISignalingSession session = router.Connect(transport);

        await session.ReceiveAsync(
            new HelloMessage(SignalingProtocol.Version + 1, PeerRole.Publisher, _room),
            TestContext.CancellationToken
        );

        Assert.AreEqual(
            SignalingErrorCode.VersionMismatch,
            transport.Single<SignalingErrorMessage>().Code
        );
    }

    [TestMethod]
    public async Task Subscriber_JoiningPopulatedRoom_SeesPublisherAndPublisherIsNotified()
    {
        var router = new SignalingRouter();
        var pubTransport = new CapturingTransport();
        var subTransport = new CapturingTransport();
        await using ISignalingSession publisher = router.Connect(pubTransport);
        await using ISignalingSession subscriber = router.Connect(subTransport);

        await publisher.ReceiveAsync(
            new HelloMessage(SignalingProtocol.Version, PeerRole.Publisher, _room),
            TestContext.CancellationToken
        );
        await subscriber.ReceiveAsync(
            new HelloMessage(SignalingProtocol.Version, PeerRole.Subscriber, _room),
            TestContext.CancellationToken
        );

        // The subscriber's welcome lists the publisher.
        WelcomeMessage subWelcome = subTransport.Single<WelcomeMessage>();
        Assert.HasCount(1, subWelcome.RoomState.Peers);
        Assert.AreEqual(PeerRole.Publisher, subWelcome.RoomState.Peers[0].Role);
        Assert.AreEqual(publisher.PeerId, subWelcome.RoomState.Peers[0].PeerId);

        // The publisher is told the subscriber joined.
        PeerJoinedMessage joined = pubTransport.Single<PeerJoinedMessage>();
        Assert.AreEqual(subscriber.PeerId, joined.Peer.PeerId);
        Assert.AreEqual(PeerRole.Subscriber, joined.Peer.Role);
    }

    [TestMethod]
    public async Task Sdp_IsRoutedToTarget_WithFromStamped()
    {
        var router = new SignalingRouter();
        var pubTransport = new CapturingTransport();
        var subTransport = new CapturingTransport();
        await using ISignalingSession publisher = router.Connect(pubTransport);
        await using ISignalingSession subscriber = router.Connect(subTransport);

        await publisher.ReceiveAsync(
            new HelloMessage(SignalingProtocol.Version, PeerRole.Publisher, _room),
            TestContext.CancellationToken
        );
        await subscriber.ReceiveAsync(
            new HelloMessage(SignalingProtocol.Version, PeerRole.Subscriber, _room),
            TestContext.CancellationToken
        );
        // ! The test fails here when there is none.
        PeerId subId = subscriber.PeerId!.Value;
        // ! The test fails here when there is none.
        PeerId pubId = publisher.PeerId!.Value;

        await publisher.ReceiveAsync(
            new SdpMessage(SdpKind.Offer, "sdp-body", To: subId),
            TestContext.CancellationToken
        );

        SdpMessage routed = subTransport.Single<SdpMessage>();
        Assert.AreEqual("sdp-body", routed.Sdp);
        Assert.AreEqual(
            pubId,
            routed.From,
            "the router stamps From from the originating session, not the client."
        );
        Assert.AreEqual(subId, routed.To);
    }

    [TestMethod]
    public async Task PeerControl_IsRoutedToTarget_WithFromStamped()
    {
        var router = new SignalingRouter();
        var pubTransport = new CapturingTransport();
        var subTransport = new CapturingTransport();
        await using ISignalingSession publisher = router.Connect(pubTransport);
        await using ISignalingSession subscriber = router.Connect(subTransport);

        await publisher.ReceiveAsync(
            new HelloMessage(SignalingProtocol.Version, PeerRole.Publisher, _room),
            TestContext.CancellationToken
        );
        await subscriber.ReceiveAsync(
            new HelloMessage(SignalingProtocol.Version, PeerRole.Subscriber, _room),
            TestContext.CancellationToken
        );
        // ! The test fails here when there is none.
        PeerId subId = subscriber.PeerId!.Value;
        // ! The test fails here when there is none.
        PeerId pubId = publisher.PeerId!.Value;

        await publisher.ReceiveAsync(
            new PeerControlMessage("stream.alpha", "1", To: subId),
            TestContext.CancellationToken
        );

        PeerControlMessage routed = subTransport.Single<PeerControlMessage>();
        Assert.AreEqual("stream.alpha", routed.Topic);
        Assert.AreEqual("1", routed.Payload);
        Assert.AreEqual(
            pubId,
            routed.From,
            "the router stamps From from the originating session, not the client."
        );
        Assert.AreEqual(subId, routed.To);
    }

    [TestMethod]
    public async Task PeerControl_WithoutTarget_FansOutToTheRestOfTheRoom()
    {
        var router = new SignalingRouter();
        var pubTransport = new CapturingTransport();
        var subTransport = new CapturingTransport();
        await using ISignalingSession publisher = router.Connect(pubTransport);
        await using ISignalingSession subscriber = router.Connect(subTransport);

        await publisher.ReceiveAsync(
            new HelloMessage(SignalingProtocol.Version, PeerRole.Publisher, _room),
            TestContext.CancellationToken
        );
        await subscriber.ReceiveAsync(
            new HelloMessage(SignalingProtocol.Version, PeerRole.Subscriber, _room),
            TestContext.CancellationToken
        );
        // ! The test fails here when there is none.
        PeerId pubId = publisher.PeerId!.Value;

        await publisher.ReceiveAsync(
            new PeerControlMessage("room.note", "hi", To: null),
            TestContext.CancellationToken
        );

        PeerControlMessage fanned = subTransport.Single<PeerControlMessage>();
        Assert.AreEqual("room.note", fanned.Topic);
        Assert.AreEqual(pubId, fanned.From);
        Assert.IsFalse(
            pubTransport.Any<PeerControlMessage>(),
            "the sender does not receive its own broadcast."
        );
    }

    [TestMethod]
    public async Task PeerLeaving_NotifiesOthers()
    {
        var router = new SignalingRouter();
        var pubTransport = new CapturingTransport();
        var subTransport = new CapturingTransport();
        ISignalingSession publisher = router.Connect(pubTransport);
        await using ISignalingSession subscriber = router.Connect(subTransport);

        await publisher.ReceiveAsync(
            new HelloMessage(SignalingProtocol.Version, PeerRole.Publisher, _room),
            TestContext.CancellationToken
        );
        await subscriber.ReceiveAsync(
            new HelloMessage(SignalingProtocol.Version, PeerRole.Subscriber, _room),
            TestContext.CancellationToken
        );
        // ! The test fails here when there is none.
        PeerId pubId = publisher.PeerId!.Value;

        await publisher.DisposeAsync();

        PeerLeftMessage left = subTransport.Single<PeerLeftMessage>();
        Assert.AreEqual(pubId, left.PeerId);
    }

    [TestMethod]
    public async Task PeersJoiningAtOnce_LearnOfEachOther_AfterTheirWelcome()
    {
        var router = new SignalingRouter();
        var welcome = new TaskCompletionSource();
        var pubTransport = new CapturingTransport(welcome.Task);
        var subTransport = new CapturingTransport();
        await using ISignalingSession publisher = router.Connect(pubTransport);
        await using ISignalingSession subscriber = router.Connect(subTransport);

        Task publishing = Join(publisher, PeerRole.Publisher);
        Task subscribing = Join(subscriber, PeerRole.Subscriber);
        Assert.IsFalse(
            pubTransport.Any<SignalingMessage>(),
            "nothing reaches a peer before its welcome."
        );
        welcome.SetResult();
        await Task.WhenAll(publishing, subscribing);

        Assert.HasCount(1, subTransport.Single<WelcomeMessage>().RoomState.Peers);
        Assert.AreEqual(
            subscriber.PeerId,
            pubTransport.Single<PeerJoinedMessage>().Peer.PeerId,
            "the publisher learns of a peer that joined while it was being welcomed."
        );
        Assert.IsInstanceOfType<WelcomeMessage>(pubTransport.First());
    }

    [TestMethod]
    public async Task LastPeerLeaving_WhileAnotherIsWelcomed_KeepsTheRoom()
    {
        var router = new SignalingRouter();
        var welcome = new TaskCompletionSource();
        var thirdTransport = new CapturingTransport();
        ISignalingSession publisher = router.Connect(new CapturingTransport());
        await using ISignalingSession subscriber = router.Connect(
            new CapturingTransport(welcome.Task)
        );
        await using ISignalingSession third = router.Connect(thirdTransport);

        await Join(publisher, PeerRole.Publisher);
        Task joining = Join(subscriber, PeerRole.Subscriber);
        Task leaving = publisher.DisposeAsync().AsTask();
        welcome.SetResult();
        await Task.WhenAll(joining, leaving);
        await Join(third, PeerRole.Subscriber);

        Assert.AreEqual(
            subscriber.PeerId,
            thirdTransport.Single<WelcomeMessage>().RoomState.Peers.Single().PeerId
        );
    }

    [TestMethod]
    public async Task ReservedRoom_NobodyJoins_IsClosed_AndAJoinedOneStays()
    {
        FakeTimeProvider time = new();
        var router = new SignalingRouter(timeProvider: time);
        RoomCode unused = router.CreateRoom();
        RoomCode used = router.CreateRoom();
        await using ISignalingSession publisher = router.Connect(new CapturingTransport());
        await Join(publisher, PeerRole.Publisher, used);

        time.Advance(TimeSpan.FromHours(1));
        _ = router.CreateRoom();

        var lateTransport = new CapturingTransport();
        await using ISignalingSession late = router.Connect(lateTransport);
        await Join(late, PeerRole.Subscriber, unused);
        Assert.AreEqual(
            SignalingErrorCode.RoomNotFound,
            lateTransport.Single<SignalingErrorMessage>().Code
        );
        await Join(late, PeerRole.Subscriber, used);
        Assert.HasCount(1, lateTransport.Single<WelcomeMessage>().RoomState.Peers);
    }

    private Task Join(ISignalingSession session, PeerRole role, RoomCode? room = null) =>
        session
            .ReceiveAsync(
                new HelloMessage(SignalingProtocol.Version, role, room ?? _room),
                TestContext.CancellationToken
            )
            .AsTask();

    /// <summary>An <see cref="ISignalingPeerTransport"/> that records what the router sends to a peer.</summary>
    private sealed class CapturingTransport(Task? welcome = null) : ISignalingPeerTransport
    {
        private readonly List<SignalingMessage> _sent = [];

        public async ValueTask SendAsync(
            SignalingMessage message,
            CancellationToken cancellationToken = default
        )
        {
            if (message is WelcomeMessage && welcome is not null)
            {
                await welcome.WaitAsync(cancellationToken);
            }

            lock (_sent)
            {
                _sent.Add(message);
            }
        }

        public SignalingMessage First()
        {
            lock (_sent)
            {
                return _sent[0];
            }
        }

        public T Single<T>()
            where T : SignalingMessage
        {
            lock (_sent)
            {
                return _sent.OfType<T>().Single();
            }
        }

        public bool Any<T>()
            where T : SignalingMessage
        {
            lock (_sent)
            {
                return _sent.OfType<T>().Any();
            }
        }
    }

    public TestContext TestContext { get; set; }
}
