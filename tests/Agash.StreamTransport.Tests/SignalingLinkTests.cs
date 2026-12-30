using System.Threading.Channels;

namespace Agash.StreamTransport.Tests;

/// <summary>What the room client and the direct channel do with the link they run over.</summary>
[TestClass]
public sealed class SignalingLinkTests(TestContext context)
{
    [TestMethod]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task Join_WhenTheLinkClosesBeforeTheWelcome_Fails()
    {
        await using ScriptedLink link = new();
        link.Close();

        await Assert.ThrowsExactlyAsync<IOException>(() =>
            RoomClient.JoinAsync(
                link,
                new RoomCode("ROOM"),
                PeerRole.Subscriber,
                context.CancellationToken
            )
        );
    }

    [TestMethod]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task Join_WhenTheLinkFailsBeforeTheWelcome_ReportsWhy()
    {
        await using ScriptedLink link = new();
        link.Close(new FormatException("broken"));

        await Assert.ThrowsExactlyAsync<FormatException>(() =>
            RoomClient.JoinAsync(
                link,
                new RoomCode("ROOM"),
                PeerRole.Subscriber,
                context.CancellationToken
            )
        );
    }

    [TestMethod]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task DirectChannel_CarriesDescriptionsAndCandidatesBothWays()
    {
        await using ScriptedLink link = new();
        await using DirectSignalingChannel channel = new(link);
        RecordingSignalingReceiver receiver = new();
        using IDisposable connection = await channel.ConnectAsync(
            receiver,
            context.CancellationToken
        );
        link.Arrive(new SdpMessage(SdpKind.Offer, "offer"));
        link.Arrive(new IceMessage("candidate", "0", 0));
        link.Close();

        await channel.RunAsync(context.CancellationToken);
        await channel.SendDescriptionAsync(
            new SessionDescription(SdpKind.Answer, "answer"),
            context.CancellationToken
        );
        await channel.SendCandidateAsync(
            new IceCandidateInit("mine", "0", 0),
            context.CancellationToken
        );

        CollectionAssert.AreEqual(
            new object[]
            {
                new SessionDescription(SdpKind.Offer, "offer"),
                new IceCandidateInit("candidate", "0", 0),
            },
            receiver.Received
        );
        CollectionAssert.AreEqual(
            new SignalingMessage[]
            {
                new SdpMessage(SdpKind.Answer, "answer"),
                new IceMessage("mine", "0", 0),
            },
            link.Sent
        );
    }

    private sealed class ScriptedLink : IDuplexSignalingTransport
    {
        private readonly Channel<SignalingMessage> _inbound =
            Channel.CreateUnbounded<SignalingMessage>();

        public List<SignalingMessage> Sent { get; } = [];

        public void Arrive(SignalingMessage message) =>
            Assert.IsTrue(_inbound.Writer.TryWrite(message));

        public void Close(Exception? error = null) => _inbound.Writer.TryComplete(error);

        public ValueTask SendAsync(
            SignalingMessage message,
            CancellationToken cancellationToken = default
        )
        {
            Sent.Add(message);
            return ValueTask.CompletedTask;
        }

        public IAsyncEnumerable<SignalingMessage> ReceiveAsync(
            CancellationToken cancellationToken = default
        ) => _inbound.Reader.ReadAllAsync(cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
