using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using Agash.StreamTransport.Signaling;
using Microsoft.Extensions.DependencyInjection;

namespace Agash.StreamTransport.Tests;

/// <summary>
/// End-to-end through a real WebSocket relay running in-process: a publisher and a subscriber each
/// connect a <see cref="RoomClient"/> to the relay, the publisher fans audio out via
/// <see cref="MediaPublisher"/>, and the subscriber decodes it via <see cref="MediaSubscriber"/>. This
/// exercises the whole signaling + media stack (room router, peer routing, ICE, SRTP, Opus) over loopback
/// WebRTC, not just an in-memory channel. The relay is in-process (no external dependency), so this runs in
/// CI. The DTLS handshake runs on a dedicated (non-pool) thread, so these no longer need to be serialized.
/// </summary>
// Categorized Integration: these drive the full real-socket stack (HttpListener relay + loopback ICE + DTLS +
// SRTP + RTP). The default CI gate excludes TestCategory=Integration and a separate non-gating job runs them.
// The per-component logic is covered deterministically by the WebRtc unit tests and the in-memory loopback
// tests.
//
[TestClass]
[TestCategory("Integration")]
public sealed class RelayIntegrationTests
{
    public TestContext TestContext { get; set; }

    // RFC 8827 section 6: the signaling link carries the fingerprints the media's authentication rests on,
    // so plain ws goes only to loopback unless the caller allows it.
    [TestMethod]
    public async Task ConnectAsync_PlainWsToAnotherHost_IsRefused() =>
        _ = await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            RoomClient.ConnectAsync(
                new Uri("ws://relay.example/ws"),
                new RoomCode("room"),
                PeerRole.Publisher,
                cancellationToken: CancellationToken.None
            )
        );

    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task PublisherAndSubscriber_OverRealRelay_DeliverDecodedAudio()
    {
        await using var relay = InProcessRelay.Start();
        var room = new RoomCode("itroom");
        await using ServiceProvider services = MediaServices.Create();
        IMediaSessionFactory sessions = services.GetRequiredService<IMediaSessionFactory>();
        MediaSessionOptions options = MediaServices.Loopback(new MediaSessionOptions());

        await using RoomClient publisherRoom = await RoomClient.ConnectAsync(
            relay.WebSocketUri,
            room,
            PeerRole.Publisher,
            cancellationToken: TestContext.CancellationToken
        );
        await using RoomClient subscriberRoom = await RoomClient.ConnectAsync(
            relay.WebSocketUri,
            room,
            PeerRole.Subscriber,
            cancellationToken: TestContext.CancellationToken
        );

        var sink = new RecordingAudioSink(target: 10);
        await using var subscriber = new MediaSubscriber(
            subscriberRoom,
            sessions,
            new MediaEndpoints { AudioSink = sink },
            options
        );
        subscriber.Start();

        await using var publisher = new MediaPublisher(
            publisherRoom,
            sessions,
            new MediaEndpoints { AudioSource = new ToneSource() },
            options
        );
        publisher.Start();

        await sink.Reached.WaitAsync(
            TimeSpan.FromSeconds(50),
            TimeProvider.System,
            TestContext.CancellationToken
        );
        Assert.IsGreaterThanOrEqualTo(10, sink.Frames);
    }

    [TestMethod]
    [Timeout(90_000, CooperativeCancellation = true)]
    public async Task Publisher_FansOutToTwoSubscribers_OverRealRelay()
    {
        await using var relay = InProcessRelay.Start();
        var room = new RoomCode("fanout");
        using CapturingLoggerFactory log = new();
        await using ServiceProvider services = MediaServices.Create(log);
        IMediaSessionFactory sessions = services.GetRequiredService<IMediaSessionFactory>();
        MediaSessionOptions options = MediaServices.Loopback(new MediaSessionOptions());

        await using RoomClient publisherRoom = await RoomClient.ConnectAsync(
            relay.WebSocketUri,
            room,
            PeerRole.Publisher,
            cancellationToken: TestContext.CancellationToken
        );
        await using RoomClient sub1Room = await RoomClient.ConnectAsync(
            relay.WebSocketUri,
            room,
            PeerRole.Subscriber,
            cancellationToken: TestContext.CancellationToken
        );
        await using RoomClient sub2Room = await RoomClient.ConnectAsync(
            relay.WebSocketUri,
            room,
            PeerRole.Subscriber,
            cancellationToken: TestContext.CancellationToken
        );

        var sink1 = new RecordingAudioSink(target: 10);
        var sink2 = new RecordingAudioSink(target: 10);
        await using var sub1 = new MediaSubscriber(
            sub1Room,
            sessions,
            new MediaEndpoints { AudioSink = sink1 },
            options
        );
        await using var sub2 = new MediaSubscriber(
            sub2Room,
            sessions,
            new MediaEndpoints { AudioSink = sink2 },
            options
        );
        sub1.Start();
        sub2.Start();

        await using var publisher = new MediaPublisher(
            publisherRoom,
            sessions,
            new MediaEndpoints { AudioSource = new ToneSource() },
            options
        );
        publisher.Start();

        try
        {
            await Task.WhenAll(sink1.Reached, sink2.Reached)
                .WaitAsync(
                    TimeSpan.FromSeconds(20),
                    TimeProvider.System,
                    TestContext.CancellationToken
                );
        }
        catch (TimeoutException)
        {
            // Reported by the assertion below, with the log.
        }

        Assert.IsTrue(
            sink1.Frames >= 10 && sink2.Frames >= 10,
            $"Expected >=10 decoded audio frames at each subscriber, got {sink1.Frames} and {sink2.Frames}.\n=== log ===\n{log.Dump()}"
        );
        Assert.HasCount(2, publisher.Sessions);
    }

    /// <summary>A minimal WebSocket signaling relay over <see cref="HttpListener"/>, backed by the room router.</summary>
    [SuppressMessage(
        "Design",
        "CA1031",
        Justification = "A test relay: a peer or listener that goes away must not take the others with it."
    )]
    private sealed class InProcessRelay : IAsyncDisposable
    {
        private readonly HttpListener _listener;
        private readonly SignalingRouter _router = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _accept;

        private InProcessRelay(HttpListener listener, int port)
        {
            _listener = listener;
            WebSocketUri = new Uri(
                string.Create(CultureInfo.InvariantCulture, $"ws://localhost:{port}/ws")
            );
            _accept = Task.Run(AcceptLoopAsync);
        }

        public Uri WebSocketUri { get; }

        public static InProcessRelay Start()
        {
            int port = FreePort();
            var listener = new HttpListener();
            listener.Prefixes.Add(
                string.Create(CultureInfo.InvariantCulture, $"http://localhost:{port}/")
            );
            listener.Start();
            return new InProcessRelay(listener, port);
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            _listener.Close();
            try
            {
                await _accept.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Teardown race.
            }

            _cts.Dispose();
        }

        private static int FreePort()
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    return; // listener stopped.
                }

                if (!context.Request.IsWebSocketRequest)
                {
                    context.Response.StatusCode = 400;
                    context.Response.Close();
                    continue;
                }

                // Observed, not fire-and-forget: a peer whose handshake threw used to vanish silently,
                // and the test then sat waiting for media that could never arrive until its timeout.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandlePeerAsync(context).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        await Console.Error.WriteLineAsync($"Relay peer handling failed: {ex}");
                    }
                });
            }
        }

        private async Task HandlePeerAsync(HttpListenerContext context)
        {
            HttpListenerWebSocketContext wsContext = await context
                .AcceptWebSocketAsync(subProtocol: null)
                .ConfigureAwait(false);
            await using var transport = new WebSocketSignalingTransport(wsContext.WebSocket);

            await using ISignalingSession session = _router.Connect(transport);
            try
            {
                await foreach (
                    SignalingMessage message in transport
                        .ReceiveAsync(_cts.Token)
                        .ConfigureAwait(false)
                )
                {
                    await session.ReceiveAsync(message, _cts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // Peer disconnected.
            }
        }
    }
}
