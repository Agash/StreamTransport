using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Tests;

// ECN for RTP end to end (RFC 6679, RFC 8888 section 7): negotiated, validated on the path, and carried only
// by media.
[TestClass]
public sealed class EcnSessionTests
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

    private enum Kind
    {
        Stun,
        Dtls,
        Rtp,
        Rtcp,
    }

    public TestContext TestContext { get; set; }

    [TestMethod]
    public void EcnCapableRtp_IsWrittenAndRead()
    {
        ImmutableArray<SdpCodec> codecs = [_h264];
        SdpDescription description = new()
        {
            Media =
            [
                new SdpMediaDescription
                {
                    Kind = SdpMediaKind.Video,
                    Mid = "0",
                    Codecs = codecs,
                    IceUfrag = "ufrag",
                    IcePwd = "passwordpasswordpassword",
                    Fingerprints = [_certificate.Fingerprint],
                    Ecn = new SdpEcnCapability(["rtp", "ice"], "setonly", "1"),
                },
            ],
        };

        string text = SdpWriter.Write(description);
        Assert.Contains("a=ecn-capable-rtp: rtp,ice mode=setonly; ect=1", text);
        Assert.IsTrue(SdpReader.TryParse(text, out SdpDescription? read));
        // ! The test fails here when there is none.
        SdpEcnCapability ecn = read.Media[0].Ecn!;
        Assert.AreSequenceEqual(["rtp", "ice"], [.. ecn.Methods]);
        Assert.IsTrue(ecn.CanSet);
        Assert.IsFalse(ecn.CanRead);
        Assert.AreEqual("1", ecn.Ect);
    }

    // The path carries ECN: validation succeeds, media is marked ECT(1), and nothing else ever is.
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task CleanPath_ValidatesAndMarksOnlyMedia()
    {
        Datagrams seen = new();
        await using Session session = await Session.ConnectAsync(seen.Record);

        await session.SendUntilAsync(
            () => session.Sender.EcnState == EcnState.Capable,
            TestContext.CancellationToken
        );

        Assert.AreEqual(EcnState.Capable, session.Sender.EcnState);
        Assert.Contains(EcnCodepoint.Ect1, seen.Of(Kind.Rtp));
        Assert.IsTrue(
            seen.Of(Kind.Rtcp).All(static e => e == EcnCodepoint.NotEct),
            "RTCP is never ECT"
        );
        Assert.IsTrue(
            seen.Of(Kind.Stun).All(static e => e == EcnCodepoint.NotEct),
            "STUN is never ECT"
        );
        Assert.IsTrue(
            seen.Of(Kind.Dtls).All(static e => e == EcnCodepoint.NotEct),
            "DTLS is never ECT"
        );
    }

    // A middlebox that clears the ECN field: the validator sees marks arrive unmarked and stops marking.
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task BleachingPath_FailsValidationAndStopsMarking()
    {
        await using Session session = await Session.ConnectAsync(
            static (_, _) => EcnCodepoint.NotEct
        );

        await session.SendUntilAsync(
            () => session.Sender.EcnState == EcnState.Failed,
            TestContext.CancellationToken
        );

        Assert.AreEqual(EcnState.Failed, session.Sender.EcnState);
    }

    // A peer that did not ask for ECT(1) gets ECT(0), and the controller answers CE classically.
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task PeerWithoutEct1Preference_GetsEct0()
    {
        Datagrams seen = new();
        await using Session session = await Session.ConnectAsync(seen.Record, answerEct: null);

        await session.SendUntilAsync(
            () => seen.Of(Kind.Rtp).Contains(EcnCodepoint.Ect0),
            TestContext.CancellationToken
        );

        Assert.Contains(EcnCodepoint.Ect0, seen.Of(Kind.Rtp));
        Assert.DoesNotContain(EcnCodepoint.Ect1, seen.Of(Kind.Rtp));
    }

    // Every datagram's kind (RFC 7983 demultiplexing, RFC 5761 for RTCP) and the codepoint it was sent with.
    private sealed class Datagrams
    {
        private readonly ConcurrentQueue<(Kind Kind, EcnCodepoint Ecn)> _seen = new();

        public EcnCodepoint Record(byte[] data, EcnCodepoint ecn)
        {
            Kind? kind = data[0] switch
            {
                <= 3 => Kind.Stun,
                >= 20 and <= 63 => Kind.Dtls,
                >= 128 and <= 191 when data.Length > 1 && data[1] is >= 192 and <= 223 => Kind.Rtcp,
                >= 128 and <= 191 => Kind.Rtp,
                _ => null,
            };
            if (kind is { } k)
            {
                _seen.Enqueue((k, ecn));
            }

            return ecn;
        }

        public EcnCodepoint[] Of(Kind kind) =>
            [.. _seen.Where(s => s.Kind == kind).Select(static s => s.Ecn)];
    }

    // A sender with a congestion controller and a receiver, on the in-memory network.
    private sealed class Session : IAsyncDisposable
    {
        private Session(PeerConnection sender, PeerConnection receiver)
        {
            Sender = sender;
            Receiver = receiver;
        }

        public PeerConnection Sender { get; }

        public PeerConnection Receiver { get; }

        public static async Task<Session> ConnectAsync(
            Func<byte[], EcnCodepoint, EcnCodepoint> path,
            string? answerEct = "1"
        )
        {
            InMemoryIceNetwork network = new() { Remark = path };
            PeerConnection sender = new(
                new PeerConnectionOptions
                {
                    Media = [new MediaLine("0", SdpMediaKind.Video, 0xAAAA_0001, [_h264])],
                    SocketFactory = network.Factory(IPAddress.Parse("10.0.0.1")),
                },
                _certificate,
                controller: new ScreamCongestionController()
            );
            PeerConnection receiver = new(
                new PeerConnectionOptions
                {
                    Media = [new MediaLine("0", SdpMediaKind.Video, 0xBBBB_0001, [_h264])],
                    SocketFactory = network.Factory(IPAddress.Parse("10.0.0.2")),
                },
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
            SdpDescription answer = receiver.CreateAnswer();
            if (answerEct is null)
            {
                string silent = SdpWriter
                    .Write(answer)
                    .Replace("; ect=1", "", StringComparison.Ordinal);
                Assert.IsTrue(SdpReader.TryParse(silent, out SdpDescription? read));
                answer = read;
            }

            sender.SetRemoteDescription(answer, SdpType.Answer);
            await connected.Task.WaitAsync(TimeSpan.FromSeconds(30), TimeProvider.System);
            return new Session(sender, receiver);
        }

        // Sends video at a frame rate until the condition holds or the guard runs out.
        public async Task SendUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
        {
            using PeriodicTimer frames = new(TimeSpan.FromMilliseconds(10), TimeProvider.System);
            using CancellationTokenSource limit = new(
                TimeSpan.FromSeconds(20),
                TimeProvider.System
            );
            using var guard = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                limit.Token
            );
            uint timestamp = 0;
            try
            {
                while (!condition() && await frames.WaitForNextTickAsync(guard.Token))
                {
                    _ = Sender.TrySendRtp(
                        96,
                        0xAAAA_0001,
                        timestamp += 900,
                        marker: true,
                        [0x65, 1, 2, 3]
                    );
                }
            }
            catch (OperationCanceledException)
            {
                // The guard ran out; the caller asserts on the condition.
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Sender.DisposeAsync();
            await Receiver.DisposeAsync();
        }
    }
}
