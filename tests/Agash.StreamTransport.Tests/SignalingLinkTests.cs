using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Threading.Channels;
using Agash.StreamTransport.Signaling;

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

        Assert.AreSequenceEqual(
            new object[]
            {
                new SessionDescription(SdpKind.Offer, "offer"),
                new IceCandidateInit("candidate", "0", 0),
            },
            receiver.Received
        );
        Assert.AreSequenceEqual(
            new SignalingMessage[]
            {
                new SdpMessage(SdpKind.Answer, "answer"),
                new IceMessage("mine", "0", 0),
            },
            link.Sent
        );
    }

    [TestMethod]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task WebSocketLink_MessageOverTheLimit_ClosesTheConnection()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        using TcpClient client = new();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, context.CancellationToken);
        using TcpClient server = await listener.AcceptTcpClientAsync(context.CancellationToken);
        using var sending = WebSocket.CreateFromStream(
            client.GetStream(),
            new WebSocketCreationOptions { IsServer = false }
        );
        using var receiving = WebSocket.CreateFromStream(
            server.GetStream(),
            new WebSocketCreationOptions { IsServer = true }
        );
        await using WebSocketSignalingTransport link = new(receiving);

        // The start of a message that never ends: the limit applies before the end is seen.
        Task flood = Task.Run(
            async () =>
            {
                byte[] part = new byte[64 * 1024];
                for (int sent = 0; sent <= 1024 * 1024; sent += part.Length)
                {
                    await sending.SendAsync(
                        part,
                        WebSocketMessageType.Text,
                        endOfMessage: false,
                        context.CancellationToken
                    );
                }
            },
            context.CancellationToken
        );
        await foreach (SignalingMessage message in link.ReceiveAsync(context.CancellationToken))
        {
            Assert.Fail($"{message} arrived.");
        }

        await flood;
        ValueWebSocketReceiveResult close = await sending.ReceiveAsync(
            new Memory<byte>(new byte[128]),
            context.CancellationToken
        );
        Assert.AreEqual(WebSocketMessageType.Close, close.MessageType);
        Assert.AreEqual(WebSocketCloseStatus.MessageTooBig, sending.CloseStatus);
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
