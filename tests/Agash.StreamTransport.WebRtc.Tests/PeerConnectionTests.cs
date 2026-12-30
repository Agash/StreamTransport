using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Tests;

/// <summary>
/// The full-stack end-to-end test: two <see cref="PeerConnection"/>s negotiate an offer/answer, trickle
/// candidates, connect (ICE, then DTLS-SRTP), and exchange encrypted RTP. This exercises every layer
/// together: STUN, ICE, DTLS, SRTP, RTP, SDP.
/// </summary>
/// <remarks>
/// They run on an <see cref="InMemoryIceNetwork"/>, so nothing binds the machine's interfaces and the
/// tests run alongside each other in parallel. Real sockets are covered by the agent's loopback tests.
/// </remarks>
[TestClass]
public sealed class PeerConnectionTests
{
    // Negotiation only: ICE starts with the offer and gathers here, never on the machine's interfaces.
    private static readonly InMemoryIceNetwork _offlineNetwork = new();

    // Both peers may share one identity: each authenticates the other by the fingerprint it signalled.
    private static readonly RtcCertificate _certificate = RtcCertificate.Generate();

    [TestMethod]
    [Timeout(90_000, CooperativeCancellation = true)]
    public async Task OfferAnswer_ConnectsAndDeliversEncryptedRtp()
    {
        InMemoryIceNetwork network = new();
        var opusCodec = new SdpCodec(111, "opus", 48000, 2, FormatParameters: null, []);
        var offererOptions = new PeerConnectionOptions
        {
            SocketFactory = network.Factory(IPAddress.Parse("10.0.0.1")),
            Media = [new MediaLine("0", SdpMediaKind.Audio, LocalSsrc: 0x1111_1111, [opusCodec])],
        };
        var answererOptions = new PeerConnectionOptions
        {
            SocketFactory = network.Factory(IPAddress.Parse("10.0.0.2")),
            Media = [new MediaLine("0", SdpMediaKind.Audio, LocalSsrc: 0x2222_2222, [opusCodec])],
        };

        await using var offerer = new PeerConnection(offererOptions, _certificate);
        await using var answerer = new PeerConnection(answererOptions, _certificate);

        // Trickle ICE both ways.
        offerer.LocalIceCandidate += (_, item) => answerer.AddRemoteIceCandidate(item);
        answerer.LocalIceCandidate += (_, item) => offerer.AddRemoteIceCandidate(item);

        var offererConnected = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var answererConnected = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        offerer.StateChanged += (_, s) =>
        {
            if (s == PeerConnectionState.Connected)
            {
                offererConnected.TrySetResult();
            }
        };
        answerer.StateChanged += (_, s) =>
        {
            if (s == PeerConnectionState.Connected)
            {
                answererConnected.TrySetResult();
            }
        };

        var received = new TaskCompletionSource<(RtpHeader Header, byte[] Payload)>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        answerer.RtpReceived += (_, packet) =>
            received.TrySetResult((packet.Header, packet.Payload.ToArray()));

        // Offer / answer exchange.
        SdpDescription offer = offerer.CreateOffer();
        answerer.SetRemoteDescription(offer, SdpType.Offer);
        SdpDescription answer = answerer.CreateAnswer();
        offerer.SetRemoteDescription(answer, SdpType.Answer);

        await Task.WhenAll(offererConnected.Task, answererConnected.Task)
            .WaitAsync(
                TimeSpan.FromSeconds(60),
                TimeProvider.System,
                TestContext.CancellationToken
            );
        Assert.AreEqual(PeerConnectionState.Connected, offerer.State);
        Assert.AreEqual(PeerConnectionState.Connected, answerer.State);

        // Send an encrypted RTP packet offerer -> answerer with abs-capture-time.
        const ulong CaptureNtp = 0xE5_00_00_00_80_00_00_00;
        byte[] payload = [0xCA, 0xFE, 0xBA, 0xBE, 0x10, 0x20];
        Assert.IsTrue(
            offerer.TrySendRtp(
                payloadType: 111,
                ssrc: 0x1111_1111,
                rtpTimestamp: 160,
                marker: true,
                payload,
                new RtpExtensionValues(CaptureNtp)
            )
        );

        (RtpHeader header, byte[] got) = await received.Task.WaitAsync(
            TimeSpan.FromSeconds(30),
            TimeProvider.System,
            TestContext.CancellationToken
        );
        Assert.AreEqual(111, header.PayloadType);
        Assert.AreEqual(0x1111_1111u, header.Ssrc);
        Assert.AreEqual(160u, header.Timestamp);
        Assert.IsTrue(header.Marker);
        Assert.AreEqual(CaptureNtp, header.AbsoluteCaptureTimeNtp);
        Assert.AreSequenceEqual(payload, got);
    }

    // Closing takes the transport from a handshake under way: nothing it does afterwards moves the closed
    // connection on, and what the peer sent is not taken for a failure.
    [TestMethod]
    [Timeout(90_000, CooperativeCancellation = true)]
    public async Task Dispose_DuringTheHandshake_StaysClosed()
    {
        InMemoryIceNetwork network = new();
        TaskCompletionSource handshaking = new(TaskCreationOptions.RunContinuationsAsynchronously);
        network.Drop = (_, _, datagram) =>
        {
            // RFC 7983: DTLS starts with 20 to 63. Lost, so that the handshake never ends by itself.
            bool dtls = datagram[0] is >= 20 and <= 63;
            if (dtls)
            {
                handshaking.TrySetResult();
            }

            return dtls;
        };
        SdpCodec opus = new(111, "opus", 48000, 2, FormatParameters: null, []);
        PeerConnection offerer = new(Options("10.0.0.1", 0x1111_1111), _certificate);
        await using PeerConnection answerer = new(Options("10.0.0.2", 0x2222_2222), _certificate);
        offerer.LocalIceCandidate += (_, item) => answerer.AddRemoteIceCandidate(item);
        answerer.LocalIceCandidate += (_, item) => offerer.AddRemoteIceCandidate(item);
        ConcurrentQueue<PeerConnectionState> states = new();
        offerer.StateChanged += (_, state) => states.Enqueue(state);
        answerer.SetRemoteDescription(offerer.CreateOffer(), SdpType.Offer);
        offerer.SetRemoteDescription(answerer.CreateAnswer(), SdpType.Answer);
        await handshaking.Task;

        await offerer.DisposeAsync();

        Assert.AreEqual(PeerConnectionState.Closed, offerer.State);
        Assert.AreEqual(PeerConnectionState.Closed, states.Last());
        Assert.DoesNotContain(PeerConnectionState.Failed, states);

        PeerConnectionOptions Options(string address, uint ssrc) =>
            new()
            {
                SocketFactory = network.Factory(IPAddress.Parse(address)),
                Media = [new MediaLine("0", SdpMediaKind.Audio, LocalSsrc: ssrc, [opus])],
            };
    }

    [TestMethod]
    [Timeout(90_000, CooperativeCancellation = true)]
    public async Task Mobility_Recovery_ReconnectsAndPreservesSrtpSession()
    {
        InMemoryIceNetwork network = new();
        // Connect, then force a mobility recovery on the sender. A packet sent AFTER recovery must still
        // decrypt at the receiver - which only works if the SRTP session (keys + rollover counter) was
        // preserved across the re-probe, the core mobility guarantee.
        var opus = new SdpCodec(111, "opus", 48000, 2, FormatParameters: null, []);
        var offererOptions = new PeerConnectionOptions
        {
            SocketFactory = network.Factory(IPAddress.Parse("10.0.0.1")),
            Media = [new MediaLine("0", SdpMediaKind.Audio, LocalSsrc: 0x1111_1111, [opus])],
        };
        var answererOptions = new PeerConnectionOptions
        {
            SocketFactory = network.Factory(IPAddress.Parse("10.0.0.2")),
            Media = [new MediaLine("0", SdpMediaKind.Audio, LocalSsrc: 0x2222_2222, [opus])],
        };

        await using var offerer = new PeerConnection(offererOptions, _certificate);
        await using var answerer = new PeerConnection(answererOptions, _certificate);

        offerer.LocalIceCandidate += (_, item) => answerer.AddRemoteIceCandidate(item);
        answerer.LocalIceCandidate += (_, item) => offerer.AddRemoteIceCandidate(item);

        var firstConnected = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        offerer.StateChanged += (_, s) =>
        {
            if (s == PeerConnectionState.Connected)
            {
                firstConnected.TrySetResult();
            }
        };

        var answererConnected = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        answerer.StateChanged += (_, s) =>
        {
            if (s == PeerConnectionState.Connected)
            {
                answererConnected.TrySetResult();
            }
        };

        Arrivals received = new();
        answerer.RtpReceived += (_, packet) => received.Record(packet.Header.Timestamp);

        SdpDescription offer = offerer.CreateOffer();
        answerer.SetRemoteDescription(offer, SdpType.Offer);
        SdpDescription answer = answerer.CreateAnswer();
        offerer.SetRemoteDescription(answer, SdpType.Answer);

        await Task.WhenAll(firstConnected.Task, answererConnected.Task)
            .WaitAsync(
                TimeSpan.FromSeconds(60),
                TimeProvider.System,
                TestContext.CancellationToken
            );

        byte[] payload = [0xCA, 0xFE, 0xBA, 0xBE];
        Assert.IsTrue(
            offerer.TrySendRtp(111, 0x1111_1111, rtpTimestamp: 1000, marker: true, payload)
        );
        await received
            .Of(1000)
            .WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, TestContext.CancellationToken);

        // Force the path recovery. The PeerConnection stays Connected (DTLS/SRTP never drop - the whole point);
        // only ICE re-probes underneath. Re-send the post-recovery packet until ICE re-nominates and it lands
        // (sends during the brief no-pair window are dropped). It decrypts only if keys + ROC survived.
        offerer.TriggerNetworkRecovery();
        await Cadence.SendUntilAsync(
            () => offerer.TrySendRtp(111, 0x1111_1111, rtpTimestamp: 2000, marker: true, payload),
            received.Of(2000),
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromSeconds(10)
        );
        Assert.IsTrue(
            received.Of(2000).IsCompleted,
            "a packet sent after recovery must still decrypt (SRTP preserved)."
        );
    }

    [TestMethod]
    [Timeout(90_000, CooperativeCancellation = true)]
    public async Task IceRestart_RotatesCredentials_AndPreservesSrtpSession()
    {
        InMemoryIceNetwork network = new();
        var opus = new SdpCodec(111, "opus", 48000, 2, FormatParameters: null, []);
        var offererOptions = new PeerConnectionOptions
        {
            SocketFactory = network.Factory(IPAddress.Parse("10.0.0.1")),
            Media = [new MediaLine("0", SdpMediaKind.Audio, LocalSsrc: 0x3333_3333, [opus])],
        };
        var answererOptions = new PeerConnectionOptions
        {
            SocketFactory = network.Factory(IPAddress.Parse("10.0.0.2")),
            Media = [new MediaLine("0", SdpMediaKind.Audio, LocalSsrc: 0x4444_4444, [opus])],
        };

        await using var offerer = new PeerConnection(offererOptions, _certificate);
        await using var answerer = new PeerConnection(answererOptions, _certificate);

        offerer.LocalIceCandidate += (_, item) => answerer.AddRemoteIceCandidate(item);
        answerer.LocalIceCandidate += (_, item) => offerer.AddRemoteIceCandidate(item);

        var firstConnected = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        offerer.StateChanged += (_, s) =>
        {
            if (s == PeerConnectionState.Connected)
            {
                firstConnected.TrySetResult();
            }
        };
        var answererConnected = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        answerer.StateChanged += (_, s) =>
        {
            if (s == PeerConnectionState.Connected)
            {
                answererConnected.TrySetResult();
            }
        };

        Arrivals received = new();
        answerer.RtpReceived += (_, packet) => received.Record(packet.Header.Timestamp);

        SdpDescription offer = offerer.CreateOffer();
        answerer.SetRemoteDescription(offer, SdpType.Offer);
        offerer.SetRemoteDescription(answerer.CreateAnswer(), SdpType.Answer);
        await Task.WhenAll(firstConnected.Task, answererConnected.Task)
            .WaitAsync(
                TimeSpan.FromSeconds(60),
                TimeProvider.System,
                TestContext.CancellationToken
            );

        string ufragBefore = offer.Media[0].IceUfrag;
        byte[] payload = [0xDE, 0xAD, 0xBE, 0xEF];
        Assert.IsTrue(
            offerer.TrySendRtp(111, 0x3333_3333, rtpTimestamp: 1000, marker: true, payload)
        );
        await received
            .Of(1000)
            .WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, TestContext.CancellationToken);

        // Full ICE restart: fresh credentials + re-gather, re-offered; the answerer restarts on the new ufrag.
        SdpDescription restartOffer = offerer.RestartIce();
        Assert.AreNotEqual(
            ufragBefore,
            restartOffer.Media[0].IceUfrag,
            "the restart must rotate the ICE ufrag."
        );
        answerer.SetRemoteDescription(restartOffer, SdpType.Offer);
        offerer.SetRemoteDescription(answerer.CreateAnswer(), SdpType.Answer);

        // A packet sent after the restart must still decrypt - the DTLS-SRTP keys + ROC survived the rollover.
        await Cadence.SendUntilAsync(
            () => offerer.TrySendRtp(111, 0x3333_3333, rtpTimestamp: 2000, marker: true, payload),
            received.Of(2000),
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromSeconds(20)
        );
        Assert.IsTrue(
            received.Of(2000).IsCompleted,
            "a packet after the ICE restart must still decrypt (SRTP preserved)."
        );
        Assert.AreEqual(PeerConnectionState.Connected, offerer.State);
    }

    [TestMethod]
    [Timeout(90_000, CooperativeCancellation = true)]
    public async Task Congestion_FeedbackLoop_IsLive_AndProducesEstimates()
    {
        InMemoryIceNetwork network = new();
        // Proves the congestion loop is actually wired in a live connection (CCFB timer + estimate event +
        // controller integration run end to end). It does not assert backoff behaviour - that needs a lossy
        // link; SCReAM's algorithm itself is unit-tested separately.
        var videoCodec = new SdpCodec(
            96,
            "H265",
            90000,
            Channels: null,
            FormatParameters: null,
            ["nack", "nack pli"]
        );
        var senderOptions = new PeerConnectionOptions
        {
            SocketFactory = network.Factory(IPAddress.Parse("10.0.0.1")),
            Media = [new MediaLine("0", SdpMediaKind.Video, LocalSsrc: 0xCCCC_0001, [videoCodec])],
        };
        var receiverOptions = new PeerConnectionOptions
        {
            SocketFactory = network.Factory(IPAddress.Parse("10.0.0.2")),
            Media = [new MediaLine("0", SdpMediaKind.Video, LocalSsrc: 0xDDDD_0001, [videoCodec])],
        };

        await using var sender = new PeerConnection(
            senderOptions,
            _certificate,
            controller: new ScreamCongestionController()
        );
        await using var receiver = new PeerConnection(receiverOptions, _certificate);

        sender.LocalIceCandidate += (_, item) => receiver.AddRemoteIceCandidate(item);
        receiver.LocalIceCandidate += (_, item) => sender.AddRemoteIceCandidate(item);

        var bothConnected = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        int connected = 0;
        void OnState(object? source, PeerConnectionState s)
        {
            if (s == PeerConnectionState.Connected && Interlocked.Increment(ref connected) == 2)
            {
                bothConnected.TrySetResult();
            }
        }

        sender.StateChanged += OnState;
        receiver.StateChanged += OnState;

        var estimate = new TaskCompletionSource<CapacityEstimate>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        sender.CapacityChanged += (_, e) => estimate.TrySetResult(e);

        SdpDescription offer = sender.CreateOffer();
        receiver.SetRemoteDescription(offer, SdpType.Offer);
        SdpDescription answer = receiver.CreateAnswer();
        sender.SetRemoteDescription(answer, SdpType.Answer);

        await bothConnected.Task.WaitAsync(
            TimeSpan.FromSeconds(60),
            TimeProvider.System,
            TestContext.CancellationToken
        );

        // Send media so the receiver has arrivals to report back via CCFB.
        byte[] payload = new byte[800];
        uint rtp = 0;
        await Cadence.SendUntilAsync(
            () => sender.TrySendRtp(96, 0xCCCC_0001, rtp += 3000, marker: true, payload),
            estimate.Task,
            TimeSpan.FromMilliseconds(10),
            TimeSpan.FromSeconds(30)
        );
        CapacityEstimate got = await estimate.Task.WaitAsync(
            TimeSpan.FromSeconds(1),
            TimeProvider.System,
            TestContext.CancellationToken
        );
        Assert.IsGreaterThan(
            0,
            got.TargetBitsPerSecond,
            "the controller should produce a positive target bitrate."
        );
        Assert.IsGreaterThanOrEqualTo(
            got.TargetBitsPerSecond,
            got.PacingBitsPerSecond,
            "pacing rate should not be below the target."
        );
    }

    [TestMethod]
    [DataRow("42e01f", "640c1f", false)]
    [DataRow("42e01f", "42e034", true)]
    [DataRow("42e01f", "42c01f", true)]
    [DataRow("42e01f", "42001f", false)]
    [DataRow("640c1f", "640c34", true)]
    [DataRow("4d001f", "640c1f", false)]
    public void H264_SameProfileAtAnyLevel_IsCompatible(string a, string b, bool compatible)
    {
        Assert.AreEqual(
            compatible,
            H264PayloadFormat.Instance.AreCompatible(
                $"packetization-mode=1;profile-level-id={a}",
                $"level-asymmetry-allowed=1;packetization-mode=1;profile-level-id={b}"
            )
        );
    }

    [TestMethod]
    public void H264_PacketizationModesDiffer_IsNotCompatible() =>
        Assert.IsFalse(
            H264PayloadFormat.Instance.AreCompatible(
                "packetization-mode=1;profile-level-id=42e01f",
                "profile-level-id=42e01f"
            )
        );

    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task OfferAnswer_BrowserH264Profiles_AnswerTheMatchingProfile()
    {
        // A browser offers several H.264 profiles; the answer takes the first that one of ours matches.
        ImmutableArray<SdpCodec> browser =
        [
            new(
                102,
                "H264",
                90000,
                Channels: null,
                "packetization-mode=1;profile-level-id=4d001f",
                []
            ),
            new(
                104,
                "H264",
                90000,
                Channels: null,
                "packetization-mode=1;profile-level-id=42e01f",
                []
            ),
            new(
                106,
                "H264",
                90000,
                Channels: null,
                "packetization-mode=1;profile-level-id=640c1f",
                []
            ),
        ];
        await using var offerer = new PeerConnection(
            new PeerConnectionOptions
            {
                SocketFactory = _offlineNetwork.Factory(IPAddress.Parse("10.0.0.1")),
                Media = [new MediaLine("0", SdpMediaKind.Video, LocalSsrc: 0xAAAA_0003, browser)],
            },
            _certificate
        );
        ImmutableArray<SdpCodec> ours =
        [
            .. H264PayloadFormat.Instance.FormatParameterSets.Select(
                (p, i) => H264PayloadFormat.Instance.ToSdpCodec(96 + i, p)
            ),
        ];
        await using var answerer = new PeerConnection(
            new PeerConnectionOptions
            {
                SocketFactory = _offlineNetwork.Factory(IPAddress.Parse("10.0.0.1")),
                Media = [new MediaLine("0", SdpMediaKind.Video, LocalSsrc: 0xBBBB_0003, ours)],
            },
            _certificate
        );

        answerer.SetRemoteDescription(offerer.CreateOffer(), SdpType.Offer);
        SdpCodec answered = answerer.CreateAnswer().Media[0].Codecs.Single();

        Assert.AreEqual(
            104,
            answered.PayloadType,
            "Main matches none of ours; Constrained Baseline does"
        );
        Assert.IsNotNull(answered.FormatParameters);
        Assert.Contains("profile-level-id=42e034", answered.FormatParameters);
    }

    [TestMethod]
    public async Task OfferAnswer_EachSideDescribesTheCodecsItSends()
    {
        var offered = new SdpCodec(
            102,
            "H264",
            90000,
            Channels: null,
            "packetization-mode=1;profile-level-id=42e01f",
            []
        );
        // The same profile at another level: each side receives up to its own.
        var supported = new SdpCodec(
            120,
            "H264",
            90000,
            Channels: null,
            "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e034",
            ["nack"]
        );
        await using var offerer = new PeerConnection(
            new PeerConnectionOptions
            {
                SocketFactory = _offlineNetwork.Factory(IPAddress.Parse("10.0.0.1")),
                Media = [new MediaLine("0", SdpMediaKind.Video, LocalSsrc: 0xAAAA_0002, [offered])],
            },
            _certificate
        );
        await using var answerer = new PeerConnection(
            new PeerConnectionOptions
            {
                SocketFactory = _offlineNetwork.Factory(IPAddress.Parse("10.0.0.1")),
                Media =
                [
                    new MediaLine("0", SdpMediaKind.Video, LocalSsrc: 0xBBBB_0002, [supported]),
                ],
            },
            _certificate
        );

        answerer.SetRemoteDescription(offerer.CreateOffer(), SdpType.Offer);
        SdpDescription answer = answerer.CreateAnswer();
        offerer.SetRemoteDescription(answer, SdpType.Answer);

        SdpCodec answered = answer.Media[0].Codecs.Single();
        Assert.AreEqual(102, answered.PayloadType, "the answer keeps the offerer's payload type");
        Assert.AreEqual(
            supported.FormatParameters,
            answered.FormatParameters,
            "and its own parameters"
        );
        NegotiatedMediaInfo atAnswerer = answerer.NegotiatedMedia.Single();
        Assert.AreEqual(supported.FormatParameters, atAnswerer.Codecs[0].FormatParameters);
        Assert.AreEqual(offered.FormatParameters, atAnswerer.RemoteCodecs[0].FormatParameters);
        NegotiatedMediaInfo atOfferer = offerer.NegotiatedMedia.Single();
        Assert.AreEqual(offered.FormatParameters, atOfferer.Codecs[0].FormatParameters);
        Assert.AreEqual(supported.FormatParameters, atOfferer.RemoteCodecs[0].FormatParameters);
    }

    [TestMethod]
    [Timeout(90_000, CooperativeCancellation = true)]
    public async Task OfferAnswer_NarrowsToMutuallySupportedCodec()
    {
        // Offerer advertises two video codecs; the answerer supports only H265.
        var h265 = new SdpCodec(
            96,
            "H265",
            90000,
            Channels: null,
            FormatParameters: null,
            ["nack", "nack pli"]
        );
        var av1 = new SdpCodec(
            98,
            "AV1",
            90000,
            Channels: null,
            FormatParameters: null,
            ["nack", "nack pli"]
        );
        var offererOptions = new PeerConnectionOptions
        {
            SocketFactory = _offlineNetwork.Factory(IPAddress.Parse("10.0.0.1")),
            Media = [new MediaLine("0", SdpMediaKind.Video, LocalSsrc: 0xAAAA_0001, [h265, av1])],
        };
        var answererOptions = new PeerConnectionOptions
        {
            SocketFactory = _offlineNetwork.Factory(IPAddress.Parse("10.0.0.1")),
            Media = [new MediaLine("0", SdpMediaKind.Video, LocalSsrc: 0xBBBB_0001, [h265])],
        };

        await using var offerer = new PeerConnection(offererOptions, _certificate);
        await using var answerer = new PeerConnection(answererOptions, _certificate);

        SdpDescription offer = offerer.CreateOffer();
        Assert.HasCount(2, offer.Media[0].Codecs, "the offer advertises both codecs.");

        answerer.SetRemoteDescription(offer, SdpType.Offer);
        SdpDescription answer = answerer.CreateAnswer();

        // The answer keeps only the codec the answerer supports, in the offerer's payload-type space.
        Assert.HasCount(1, answer.Media[0].Codecs);
        Assert.AreEqual("H265", answer.Media[0].Codecs[0].EncodingName);
        Assert.AreEqual(96, answer.Media[0].Codecs[0].PayloadType);

        Assert.AreEqual("H265", answerer.NegotiatedMedia.Single().Codecs[0].EncodingName);

        offerer.SetRemoteDescription(answer, SdpType.Answer);
        NegotiatedMediaInfo offererVideo = offerer.NegotiatedMedia.Single();
        Assert.AreEqual("H265", offererVideo.Codecs[0].EncodingName);
        Assert.AreEqual(
            0xAAAA_0001u,
            offererVideo.LocalSsrc,
            "the offerer sends with its own SSRC."
        );
        await Task.CompletedTask;
    }

    [TestMethod]
    [Timeout(90_000, CooperativeCancellation = true)]
    public async Task Receiver_RequestKeyframe_ReachesSenderAsRtcpPli()
    {
        InMemoryIceNetwork network = new();
        var videoCodec = new SdpCodec(
            96,
            "H264",
            90000,
            Channels: null,
            "packetization-mode=1",
            ["nack", "nack pli"]
        );
        var senderOptions = new PeerConnectionOptions
        {
            SocketFactory = network.Factory(IPAddress.Parse("10.0.0.1")),
            Media = [new MediaLine("0", SdpMediaKind.Video, LocalSsrc: 0xAAAA_0001, [videoCodec])],
        };
        var receiverOptions = new PeerConnectionOptions
        {
            SocketFactory = network.Factory(IPAddress.Parse("10.0.0.2")),
            Media = [new MediaLine("0", SdpMediaKind.Video, LocalSsrc: 0xBBBB_0001, [videoCodec])],
        };

        await using var sender = new PeerConnection(senderOptions, _certificate);
        await using var receiver = new PeerConnection(receiverOptions, _certificate);

        sender.LocalIceCandidate += (_, item) => receiver.AddRemoteIceCandidate(item);
        receiver.LocalIceCandidate += (_, item) => sender.AddRemoteIceCandidate(item);

        var bothConnected = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        int connectedCount = 0;
        void OnState(object? source, PeerConnectionState s)
        {
            if (
                s == PeerConnectionState.Connected
                && Interlocked.Increment(ref connectedCount) == 2
            )
            {
                bothConnected.TrySetResult();
            }
        }

        sender.StateChanged += OnState;
        receiver.StateChanged += OnState;

        var keyframeRequested = new TaskCompletionSource<uint>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        sender.KeyframeRequested += (_, ssrc) => keyframeRequested.TrySetResult(ssrc);

        SdpDescription offer = sender.CreateOffer();
        receiver.SetRemoteDescription(offer, SdpType.Offer);
        SdpDescription answer = receiver.CreateAnswer();
        sender.SetRemoteDescription(answer, SdpType.Answer);

        await bothConnected.Task.WaitAsync(
            TimeSpan.FromSeconds(60),
            TimeProvider.System,
            TestContext.CancellationToken
        );

        // The receiver asks the sender (by the sender's media SSRC) for a keyframe; it arrives as SRTCP PLI.
        await receiver.RequestKeyframeAsync(0xAAAA_0001, TestContext.CancellationToken);

        uint requestedSsrc = await keyframeRequested.Task.WaitAsync(
            TimeSpan.FromSeconds(30),
            TimeProvider.System,
            TestContext.CancellationToken
        );
        Assert.AreEqual(0xAAAA_0001u, requestedSsrc);
    }

    public TestContext TestContext { get; set; }
}
