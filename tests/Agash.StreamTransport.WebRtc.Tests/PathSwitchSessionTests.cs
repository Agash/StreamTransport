using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Tests;

/// <summary>
/// A sender and a receiver on two interfaces each, over the in-memory network, with media flowing when the
/// selected path dies: ICE moves to the other interface, congestion control starts over for the new path
/// (RFC 9000 section 9.4) from the round trip the standby pair measured, and media carries on.
/// </summary>
[TestClass]
public sealed class PathSwitchSessionTests
{
    private const uint VideoSsrc = 0xAAAA_0001;
    private static readonly ScreamOptions _scream = new() { StartBitrateBps = 1_000_000 };
    private static readonly RtcCertificate _certificate = RtcCertificate.Generate();
    private static readonly SdpCodec _h264 = new(
        96,
        "H264",
        90000,
        Channels: null,
        "packetization-mode=1;profile-level-id=42e01f",
        ["nack", "nack pli"]
    );

    public TestContext TestContext { get; set; }

    [TestMethod]
    [Timeout(90_000, CooperativeCancellation = true)]
    public async Task SelectedPathDies_MediaMovesAndCongestionControlStartsOver()
    {
        HashSet<IPAddress> cut = [];
        ConcurrentQueue<ushort> numbers = new();
        InMemoryIceNetwork network = new()
        {
            Drop = (from, to, data) =>
            {
                if (
                    data.Length >= 12
                    && data[0] >> 6 == 2
                    && BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8)) == VideoSsrc
                )
                {
                    numbers.Enqueue(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2)));
                }

                lock (cut)
                {
                    return cut.Contains(from.Address) || cut.Contains(to.Address);
                }
            },
        };
        await using PeerConnection sender = new(
            Options(network, VideoSsrc, "10.0.0.1", "10.1.0.1"),
            _certificate,
            controller: new ScreamCongestionController(_scream)
        );
        await using PeerConnection receiver = new(
            Options(network, 0xBBBB_0001, "10.0.0.2", "10.1.0.2"),
            _certificate,
            controller: new ScreamCongestionController(_scream)
        );
        await ConnectAsync(sender, receiver);

        ConcurrentQueue<CapacityEstimate> estimates = new();
        CountWatch received = new();
        int keyframeRequests = 0;
        sender.CapacityChanged += (_, item) => estimates.Enqueue(item);
        receiver.RtpReceived += (_, _) => received.Increment();
        sender.KeyframeRequested += (_, _) => Interlocked.Increment(ref keyframeRequests);

        using var media = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.CancellationToken
        );
        Task sending = SendAsync(sender, media.Token);

        // Warm: the standby pair's keep-alives measure its round trip, feedback moves the estimate.
        // Deliberate: a warm-up window; the peer connection exposes no signal that the standby pair has
        // validated and measured its round trip.
        await Task.Delay(
            TimeSpan.FromSeconds(6),
            TimeProvider.System,
            TestContext.CancellationToken
        );
        // ! The test fails here when there is none.
        IcePath before = sender.SelectedPath!.Value;
        int keyframesBefore = Volatile.Read(ref keyframeRequests);
        estimates.Clear();
        lock (cut)
        {
            cut.Add(before.Local.Address);
        }

        // The path dies silently; ICE moves within seconds, and media reaching the receiver again is
        // the sign that it has.
        int receivedAtCut = received.Count;
        await received.UntilAsync(
            receivedAtCut + 50,
            TimeSpan.FromSeconds(20),
            TestContext.CancellationToken
        );
        // ! The test fails here when there is none.
        IcePath after = sender.SelectedPath!.Value;
        Assert.AreNotEqual(
            before.Local.Address,
            after.Local.Address,
            "ICE selected the other interface."
        );
        int receivedAtSwitch = received.Count;
        await received.UntilAsync(
            receivedAtSwitch + 300,
            TimeSpan.FromSeconds(20),
            TestContext.CancellationToken
        );
        await media.CancelAsync();
        await sending;

        TestContext.WriteLine(
            string.Create(CultureInfo.InvariantCulture, $"moved {before.Local} -> {after.Local}")
        );
        Assert.Contains(
            e =>
                e.TargetBitsPerSecond == _scream.StartBitrateBps
                && e.SmoothedRoundTrip > TimeSpan.Zero,
            estimates,
            "the controller starts over at the start rate, seeded with the new pair's round trip."
        );
        Assert.IsGreaterThan(
            receivedAtSwitch + 100,
            received.Count,
            "media carries on over the new path."
        );
        Assert.AreEqual(
            keyframesBefore,
            Volatile.Read(ref keyframeRequests),
            "the switch costs no keyframe: NACK repairs the gap."
        );

        // What waited was cut for the old path, whose size is not confirmed on the new one. It goes all the same.
        ushort[] left = [.. numbers];
        for (int i = 1; i < left.Length; i++)
        {
            Assert.AreEqual((ushort)(left[i - 1] + 1), left[i], $"packet {i} left the sender");
        }
    }

    [TestMethod]
    [Timeout(90_000, CooperativeCancellation = true)]
    public async Task RepairOverStandby_RetransmitsOnTheOtherInterface()
    {
        IPAddress? mediaPath = null;
        int lostOnMediaPath = 0;
        int repairsOnStandby = 0;
        ConcurrentDictionary<ushort, byte> dropped = new();
        InMemoryIceNetwork network = new()
        {
            Drop = (from, _, data) =>
            {
                if (data.Length < 12 || (data[0] & 0xC0) != 0x80)
                {
                    return false;
                }

                uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8));
                if (ssrc == VideoSsrc + 1 && mediaPath is { } media && !from.Address.Equals(media))
                {
                    Interlocked.Increment(ref repairsOnStandby);
                }

                if (
                    ssrc == VideoSsrc
                    && (data[1] & 0x7F) == 96
                    && Interlocked.Increment(ref lostOnMediaPath) % 25 == 0
                )
                {
                    dropped.TryAdd(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2)), 0);
                    return true;
                }

                return false;
            },
        };
        await using PeerConnection sender = new(
            Options(network, VideoSsrc, repairOverStandby: true, "10.0.0.1", "10.1.0.1"),
            _certificate,
            controller: new ScreamCongestionController(_scream)
        );
        await using PeerConnection receiver = new(
            Options(network, 0xBBBB_0001, "10.0.0.2", "10.1.0.2"),
            _certificate,
            controller: new ScreamCongestionController(_scream)
        );
        ConcurrentDictionary<ushort, byte> arrived = new();
        TaskCompletionSource repaired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool Repaired() =>
            Volatile.Read(ref repairsOnStandby) > 0
            && dropped.Keys.Count(arrived.ContainsKey) > dropped.Count / 2;
        receiver.RtpReceived += (_, packet) =>
        {
            arrived.TryAdd(packet.Header.SequenceNumber, 0);
            if (dropped.ContainsKey(packet.Header.SequenceNumber) && Repaired())
            {
                repaired.TrySetResult();
            }
        };
        await ConnectAsync(sender, receiver);

        // Let the other interface's pairs validate, then stream with loss on the media path.
        // Deliberate: a warm-up window; the peer connection exposes no signal that the standby pairs
        // have validated.
        await Task.Delay(
            TimeSpan.FromSeconds(6),
            TimeProvider.System,
            TestContext.CancellationToken
        );
        // ! The test fails here when there is none.
        mediaPath = sender.SelectedPath!.Value.Local.Address;
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(5), TimeProvider.System);
        using var media = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.CancellationToken,
            limit.Token
        );
        await SendAsync(sender, media.Token);
        if (!Repaired())
        {
            try
            {
                await repaired.Task.WaitAsync(
                    TimeSpan.FromSeconds(10),
                    TimeProvider.System,
                    TestContext.CancellationToken
                );
            }
            catch (TimeoutException)
            {
                // The assertions below report what had been repaired when the wait ran out.
            }
        }

        int recovered = dropped.Keys.Count(arrived.ContainsKey);
        TestContext.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"dropped {dropped.Count}, recovered {recovered}, repairs on standby {repairsOnStandby}"
            )
        );
        Assert.IsGreaterThan(0, repairsOnStandby, "retransmissions travel the other interface.");
        Assert.IsGreaterThan(dropped.Count / 2, recovered);
    }

    private static async Task ConnectAsync(PeerConnection a, PeerConnection b)
    {
        a.LocalIceCandidate += (_, item) => b.AddRemoteIceCandidate(item);
        b.LocalIceCandidate += (_, item) => a.AddRemoteIceCandidate(item);
        TaskCompletionSource connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int up = 0;
        void OnState(object? source, PeerConnectionState state)
        {
            if (state == PeerConnectionState.Connected && Interlocked.Increment(ref up) == 2)
            {
                connected.TrySetResult();
            }
        }

        a.StateChanged += OnState;
        b.StateChanged += OnState;
        b.SetRemoteDescription(a.CreateOffer(), SdpType.Offer);
        a.SetRemoteDescription(b.CreateAnswer(), SdpType.Answer);
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(30), TimeProvider.System);
    }

    // A frame every 10 ms, a full-size packet and a small one.
    private static async Task SendAsync(PeerConnection sender, CancellationToken cancellationToken)
    {
        using PeriodicTimer frames = new(TimeSpan.FromMilliseconds(10), TimeProvider.System);
        uint timestamp = 0;
        try
        {
            while (await frames.WaitForNextTickAsync(cancellationToken))
            {
                byte[] full = new byte[sender.MaximumRtpPayloadSize];
                full[0] = 0x65;
                timestamp += 900;
                _ = sender.TrySendRtp(96, VideoSsrc, timestamp, marker: false, full);
                _ = sender.TrySendRtp(96, VideoSsrc, timestamp, marker: true, [0x65, 1, 2, 3]);
            }
        }
        catch (OperationCanceledException)
        {
            // Deliberately not logged: the test stops the media this way.
        }
    }

    private static PeerConnectionOptions Options(
        InMemoryIceNetwork network,
        uint ssrc,
        params string[] addresses
    ) => Options(network, ssrc, repairOverStandby: false, addresses);

    private static PeerConnectionOptions Options(
        InMemoryIceNetwork network,
        uint ssrc,
        bool repairOverStandby,
        params string[] addresses
    ) =>
        new()
        {
            RepairOverStandby = repairOverStandby,
            Media =
            [
                new MediaLine("0", SdpMediaKind.Video, ssrc, [_h264, Rtx.For(97, 96)])
                {
                    RtxSsrc = ssrc + 1,
                },
            ],
            SocketFactory = network.Factory([.. addresses.Select(IPAddress.Parse)]),
        };
}
