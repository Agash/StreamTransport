using System.Buffers.Binary;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Tests;

// Path MTU discovery end to end on the in-memory network: the network drops every datagram above a size,
// as a path with a smaller MTU does, and the sender's media follows what its probes find.
[TestClass]
public sealed class PathMtuSessionTests
{
    private static readonly RtcCertificate _certificate = RtcCertificate.Generate();
    private static readonly SdpCodec _h264 = new(
        96,
        "H264",
        90000,
        Channels: null,
        "packetization-mode=1;profile-level-id=42e01f",
        ["nack", "nack pli"]
    );

    private delegate bool Loss(ReadOnlySpan<byte> datagram);

    public TestContext TestContext { get; set; }

    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task SmallerPath_MediaGrowsToJustUnderIt()
    {
        const int Limit = 1350;
        await using Session session = await Session.ConnectAsync(() => Limit);

        await session.SendUntilAsync(
            () => session.Sender.MaximumDatagramSize > Limit - 40,
            TestContext.CancellationToken
        );

        Assert.IsLessThanOrEqualTo(Limit, session.Sender.MaximumDatagramSize);
        // The binary search stops once its next step is under the 20-byte minimum change from the size last
        // probed, which after a failed probe leaves it up to twice that below the path's limit.
        Assert.IsGreaterThan(Limit - 40, session.Sender.MaximumDatagramSize);
    }

    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task PathWithoutRtx_StaysAtTheBase()
    {
        await using Session session = await Session.ConnectAsync(() => 1500, rtx: false);

        await session.SendForAsync(TimeSpan.FromSeconds(2), TestContext.CancellationToken);

        Assert.AreEqual(1200, session.Sender.MaximumDatagramSize);
    }

    // RFC 8899 section 4.3: once the path stops carrying the confirmed size, media falls back to the base.
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task PathShrinks_BlackHoleDetectionFallsBackToTheBase()
    {
        int limit = 1452;
        await using Session session = await Session.ConnectAsync(() => Volatile.Read(ref limit));
        await session.SendUntilAsync(
            () => session.Sender.MaximumDatagramSize >= 1400,
            TestContext.CancellationToken
        );
        Assert.IsGreaterThanOrEqualTo(1400, session.Sender.MaximumDatagramSize);

        Volatile.Write(ref limit, 1250);
        await session.SendUntilAsync(
            () => session.Sender.MaximumDatagramSize <= 1250,
            TestContext.CancellationToken
        );

        Assert.IsLessThanOrEqualTo(1250, session.Sender.MaximumDatagramSize);
    }

    // RFC 8899 section 3: probes are expected to be lost. Lost probes on the RTX stream must not read as
    // media that stopped arriving (RFC 8083 section 4.2), so the circuit breaker stays closed while the
    // search probes above a smaller path.
    [TestMethod]
    [Timeout(90_000, CooperativeCancellation = true)]
    public async Task ProbesLostAboveTheLimit_NeverTripTheCircuitBreaker()
    {
        int limit = 1452;
        await using Session session = await Session.ConnectAsync(() => Volatile.Read(ref limit));
        int opened = 0;
        session.Sender.CircuitBreakerChanged += (_, change) =>
        {
            if (change.State == Adaptation.CircuitBreakerState.Open)
            {
                Interlocked.Increment(ref opened);
            }
        };
        await session.SendUntilAsync(
            () => session.Sender.MaximumDatagramSize >= 1400,
            TestContext.CancellationToken
        );

        Volatile.Write(ref limit, 1250);
        await session.SendForAsync(TimeSpan.FromSeconds(12), TestContext.CancellationToken);

        Assert.AreEqual(0, Volatile.Read(ref opened));
        Assert.IsLessThanOrEqualTo(1250, session.Sender.MaximumDatagramSize);
    }

    // Retransmissions and probes share the RTX stream and wait in different queues. RFC 4588 section 4
    // has each sequence number one higher than that of the packet sent before it, whichever goes first.
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task ProbesAndRetransmissions_AreNumberedInTheOrderTheyLeave()
    {
        List<ushort> sent = [];
        int video = 0;
        await using Session session = await Session.ConnectAsync(
            data =>
            {
                if (data.Length < 12 || data[0] >> 6 != 2)
                {
                    return false;
                }

                uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
                if (ssrc == Session.RtxSsrc)
                {
                    lock (sent)
                    {
                        sent.Add(BinaryPrimitives.ReadUInt16BigEndian(data[2..]));
                    }
                }

                // Every fifth video packet is lost and asked for again; larger probes are lost, so more follow.
                return data.Length > 1250
                    || (ssrc == Session.VideoSsrc && Interlocked.Increment(ref video) % 5 == 0);
            },
            controller: new StoppingController()
        );

        await session.SendForAsync(TimeSpan.FromSeconds(4), TestContext.CancellationToken);

        ushort[] numbers;
        lock (sent)
        {
            numbers = [.. sent];
        }

        Assert.IsGreaterThan(20, numbers.Length);
        for (int i = 1; i < numbers.Length; i++)
        {
            Assert.AreEqual((ushort)(numbers[i - 1] + 1), numbers[i], $"packet {i}");
        }
    }

    // Repairs of packets made for the larger path cannot go out any more. Counted as sent, they would take
    // the video's share of the rate for as long as they are asked for.
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task PathShrinks_RepairsTooLargeForIt_AreNotCountedAsSent()
    {
        int limit = 1452;
        await using Session session = await Session.ConnectAsync(() => Volatile.Read(ref limit));
        await session.SendUntilAsync(
            () => session.Sender.MaximumDatagramSize >= 1400,
            TestContext.CancellationToken
        );
        Volatile.Write(ref limit, 1250);
        await session.SendUntilAsync(
            () => session.Sender.MaximumDatagramSize <= 1250,
            TestContext.CancellationToken
        );

        await session.SendForAsync(TimeSpan.FromSeconds(2), TestContext.CancellationToken);

        Assert.IsLessThanOrEqualTo(
            (session.Sender.CurrentLossStats.RtxPacketsSent + 1) * 1500,
            session.Sender.SentBytes(TrafficClass.Retransmission)
        );
    }

    // RFC 3550 section 5.1: the number increments by one for each packet sent, so video dropped before it
    // was sent leaves no gap, which would count as loss.
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task DiscardedVideo_LeavesNoGapInTheNumbers()
    {
        List<ushort> sent = [];
        await using Session session = await Session.ConnectAsync(
            data =>
            {
                if (
                    data.Length >= 12
                    && data[0] >> 6 == 2
                    && BinaryPrimitives.ReadUInt32BigEndian(data[8..]) == Session.VideoSsrc
                )
                {
                    lock (sent)
                    {
                        sent.Add(BinaryPrimitives.ReadUInt16BigEndian(data[2..]));
                    }
                }

                return false;
            },
            controller: new StoppingController()
        );

        int discarded = 0;
        await session.SendUntilAsync(
            () => (discarded += session.Sender.DiscardQueuedVideo()) > 50,
            TestContext.CancellationToken
        );
        await session.SendForAsync(TimeSpan.FromSeconds(1), TestContext.CancellationToken);

        Assert.IsGreaterThan(50, discarded);
        ushort[] numbers;
        lock (sent)
        {
            numbers = [.. sent];
        }

        Assert.IsGreaterThan(20, numbers.Length);
        for (int i = 1; i < numbers.Length; i++)
        {
            Assert.AreEqual((ushort)(numbers[i - 1] + 1), numbers[i], $"packet {i}");
        }
    }

    // A send window that closes for half of every fifth of a second, so what is sent meanwhile waits.
    private sealed class StoppingController : ICongestionController
    {
        private readonly ScreamCongestionController _inner = new();

        public CapacityEstimate Current => _inner.Current;

        public EcnCodepoint Ecn => _inner.Ecn;

        public void UseEcn(EcnCodepoint codepoint) => _inner.UseEcn(codepoint);

        public void OnPacketSent(in SentPacket packet) => _inner.OnPacketSent(in packet);

        public bool CanTransmit(int size, TimeSpan now) =>
            now.Milliseconds % 200 < 100 && _inner.CanTransmit(size, now);

        public void OnMediaFrame(int bytes, TimeSpan queueDelay, TimeSpan now) =>
            _inner.OnMediaFrame(bytes, queueDelay, now);

        public CapacityEstimate OnFeedback(
            ReadOnlySpan<PacketObservation> observations,
            TimeSpan? roundTrip,
            TimeSpan now
        ) => _inner.OnFeedback(observations, roundTrip, now);

        public void OnPathChanged(TimeSpan? roundTrip, TimeSpan now) =>
            _inner.OnPathChanged(roundTrip, now);

        public CapacityEstimate OnTick(TimeSpan now) => _inner.OnTick(now);
    }

    // A sender and a receiver with RTX and congestion-control feedback, on a network that drops datagrams
    // above the limit.
    private sealed class Session : IAsyncDisposable
    {
        public const uint VideoSsrc = 0xAAAA_0001;
        public const uint RtxSsrc = 0xAAAA_0002;

        private Session(PeerConnection sender, PeerConnection receiver)
        {
            Sender = sender;
            Receiver = receiver;
        }

        public PeerConnection Sender { get; }

        public PeerConnection Receiver { get; }

        public static Task<Session> ConnectAsync(Func<int> limit, bool rtx = true) =>
            ConnectAsync(data => data.Length > limit(), rtx);

        public static async Task<Session> ConnectAsync(
            Loss lost,
            bool rtx = true,
            ICongestionController? controller = null
        )
        {
            InMemoryIceNetwork network = new() { Drop = (_, _, data) => lost(data) };
            PeerConnection sender = new(
                Options(network, "10.0.0.1", VideoSsrc, rtx ? RtxSsrc : null),
                _certificate,
                controller: controller ?? new ScreamCongestionController()
            );
            PeerConnection receiver = new(
                Options(network, "10.0.0.2", 0xBBBB_0001, rtx ? 0xBBBB_0002 : null),
                _certificate,
                controller: new ScreamCongestionController()
            );
            sender.LocalIceCandidate += (_, item) => receiver.AddRemoteIceCandidate(item);
            receiver.LocalIceCandidate += (_, item) => sender.AddRemoteIceCandidate(item);
            TaskCompletionSource connected = new(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            int up = 0;
            void OnState(object? source, PeerConnectionState state)
            {
                if (state == PeerConnectionState.Connected && Interlocked.Increment(ref up) == 2)
                {
                    connected.TrySetResult();
                }
            }

            sender.StateChanged += OnState;
            receiver.StateChanged += OnState;
            receiver.SetRemoteDescription(sender.CreateOffer(), SdpType.Offer);
            sender.SetRemoteDescription(receiver.CreateAnswer(), SdpType.Answer);
            await connected.Task.WaitAsync(TimeSpan.FromSeconds(30), TimeProvider.System);
            return new Session(sender, receiver);
        }

        // Sends a frame every 10 ms, a full-size packet and a small one, until the condition holds or the
        // guard runs out.
        public async Task SendUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
        {
            using CancellationTokenSource limit = new(
                TimeSpan.FromSeconds(40),
                TimeProvider.System
            );
            using var guard = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                limit.Token
            );
            await SendAsync(condition, guard.Token);
        }

        public async Task SendForAsync(TimeSpan duration, CancellationToken cancellationToken)
        {
            using CancellationTokenSource limit = new(duration, TimeProvider.System);
            using var guard = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                limit.Token
            );
            await SendAsync(static () => false, guard.Token);
        }

        public async ValueTask DisposeAsync()
        {
            await Sender.DisposeAsync();
            await Receiver.DisposeAsync();
        }

        private static PeerConnectionOptions Options(
            InMemoryIceNetwork network,
            string address,
            uint ssrc,
            uint? rtxSsrc
        ) =>
            new()
            {
                Media =
                [
                    new MediaLine(
                        "0",
                        SdpMediaKind.Video,
                        ssrc,
                        rtxSsrc is null ? [_h264] : [_h264, Rtx.For(97, 96)]
                    )
                    {
                        RtxSsrc = rtxSsrc,
                    },
                ],
                SocketFactory = network.Factory(IPAddress.Parse(address)),
            };

        private async Task SendAsync(Func<bool> condition, CancellationToken cancellationToken)
        {
            using PeriodicTimer frames = new(TimeSpan.FromMilliseconds(10), TimeProvider.System);
            uint timestamp = 0;
            try
            {
                while (!condition() && await frames.WaitForNextTickAsync(cancellationToken))
                {
                    byte[] full = new byte[Sender.MaximumRtpPayloadSize];
                    full[0] = 0x65;
                    timestamp += 900;
                    _ = Sender.TrySendRtp(96, VideoSsrc, timestamp, marker: false, full);
                    _ = Sender.TrySendRtp(96, VideoSsrc, timestamp, marker: true, [0x65, 1, 2, 3]);
                }
            }
            catch (OperationCanceledException)
            {
                // The guard ran out; the caller asserts on the outcome.
            }
        }
    }
}
