using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Tests;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Tests;

// FlexFEC negotiated in SDP (RFC 8627 section 5): the flexfec codec with its repair window and an
// FEC-FR group pairing the media and repair SSRCs, so a receiver that sends no video still recovers the
// sender's media from its repairs.
[TestClass]
public sealed class FecNegotiationTests
{
    private const uint SenderVideo = 0xAAAA_0001;
    private const uint SenderRtx = 0xAAAA_0002;
    private const uint SenderFec = 0xAAAA_0003;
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
    public void Sdp_FecFrGroup_PairsTheMediaAndRepairSsrcs()
    {
        SdpDescription description = new()
        {
            Media =
            [
                new SdpMediaDescription
                {
                    Kind = SdpMediaKind.Video,
                    Mid = "0",
                    Codecs = [_h264, FlexFec.Codec(100)],
                    IceUfrag = "ufrag",
                    IcePwd = "passwordpasswordpassword",
                    Fingerprints = [_certificate.Fingerprint],
                    Ssrc = SenderVideo,
                    FecSsrc = SenderFec,
                    Cname = "test",
                },
            ],
        };

        string text = SdpWriter.Write(description);
        Assert.IsTrue(SdpReader.TryParse(text, out SdpDescription? read));

        Assert.Contains("a=ssrc-group:FEC-FR 2863267841 2863267843", text);
        Assert.Contains("a=rtpmap:100 flexfec/90000", text);
        Assert.Contains("a=fmtp:100 repair-window=1000000", text);
        Assert.AreEqual(SenderVideo, read.Media[0].Ssrc);
        Assert.AreEqual(SenderFec, read.Media[0].FecSsrc);
        Assert.IsTrue(FlexFec.IsFlexFec(read.Media[0].Codecs[1]));
    }

    // The receiver sends no video and announces no FEC SSRC, as a WHIP server does. Loss turns the sender's
    // FEC on through its recovery policy, and dropped packets come back from the repairs whole: the parity is
    // of the packets as they left, with the pacer's stamp and the transport-wide sequence number in them, and
    // a packet that came back by retransmission, which has other header extensions, is no part of it.
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task ReceiveOnlyPeer_RecoversLostPacketsWhole(
        bool transportFeedback,
        bool retransmits
    )
    {
        const int Frames = 120;
        const int Packets = 4;
        int mediaSeen = 0;
        int retransmissionsSeen = 0;
        ConcurrentDictionary<ushort, byte> dropped = new();
        InMemoryIceNetwork network = new()
        {
            Drop = (_, _, data) =>
            {
                if (data.Length < 12 || (data[0] & 0xC0) != 0x80)
                {
                    return false;
                }

                // Every second retransmission is lost too, which leaves those packets to the repairs.
                uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8));
                if (ssrc == SenderRtx)
                {
                    return Interlocked.Increment(ref retransmissionsSeen) % 2 == 0;
                }

                // Pairs of neighbours, which one repair cannot bring back alone. They come an odd number of
                // packets apart, so wherever the groups of four begin, some pairs fall into two of them.
                if (
                    (data[1] & 0x7F) != 96
                    || ssrc != SenderVideo
                    || Interlocked.Increment(ref mediaSeen) % 31 >= (retransmits ? 2 : 1)
                )
                {
                    return false;
                }

                dropped.TryAdd(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2)), 0);
                return true;
            },
        };
        ImmutableArray<SdpCodec> codecs = retransmits
            ? [_h264, Rtx.For(97, 96), FlexFec.Codec(100)]
            : [_h264, FlexFec.Codec(100)];
        using MeterRecorder sent = new();
        RecordingLogs logs = new();
        await using PeerConnection sender = new(
            new PeerConnectionOptions
            {
                Media =
                [
                    new MediaLine("0", SdpMediaKind.Video, SenderVideo, codecs)
                    {
                        RtxSsrc = retransmits ? SenderRtx : null,
                        FecSsrc = SenderFec,
                        Direction = SdpDirection.SendOnly,
                    },
                ],
                SocketFactory = network.Factory(IPAddress.Parse("10.0.0.1")),

                // The in-memory network has next to no round trip, where the policy repairs by
                // retransmission alone; this test is about the FEC wiring. One repair covers a frame.
                Recovery = new RecoveryPolicyOptions
                {
                    TargetUnrecoverable = 1,
                    RetransmitOnlyRoundTrip = TimeSpan.Zero,
                    SmallFrameRoundTrip = TimeSpan.Zero,
                },
            },
            _certificate,
            logs,
            controller: new ScreamCongestionController(),
            meterFactory: sent
        );
        using MeterRecorder meters = new();
        await using PeerConnection receiver = new(
            new PeerConnectionOptions
            {
                Media =
                [
                    new MediaLine("0", SdpMediaKind.Video, 0xBBBB_0001, codecs)
                    {
                        Direction = SdpDirection.RecvOnly,
                    },
                ],
                SocketFactory = network.Factory(IPAddress.Parse("10.0.0.2")),
            },
            _certificate,
            controller: new ScreamCongestionController(),
            meterFactory: meters
        );
        ConcurrentDictionary<ushort, byte> arrived = new();
        ConcurrentQueue<string> wrong = new();
        receiver.RtpReceived += (_, packet) =>
        {
            arrived.TryAdd(packet.Header.SequenceNumber, 0);
            int index = BinaryPrimitives.ReadInt32BigEndian(packet.Payload.Span);
            if (
                packet.Header.Timestamp != (uint)(index / Packets) * 3000
                || packet.Header.Mid != "0"
                || !packet.Payload.Span.SequenceEqual(Payload(index))
                || (packet.Header.Extensions.VideoTiming is null)
                    != (index % Packets != Packets - 1)
            )
            {
                wrong.Enqueue(
                    $"packet {packet.Header.SequenceNumber}, lost on the way: {dropped.ContainsKey(packet.Header.SequenceNumber)}"
                );
            }
        };
        SdpDescription offer = sender.CreateOffer();
        if (transportFeedback)
        {
            // As a browser offers it: transport-wide feedback alone.
            offer = offer with
            {
                Media =
                [
                    .. offer.Media.Select(static m => m with { CongestionControlFeedback = false }),
                ],
            };
        }

        await ConnectAsync(sender, receiver, offer);

        // The first loss turns FEC on. The last packet of a frame carries its timing, which the pacer
        // completes.
        for (int index = 0; index < Frames * Packets; index++)
        {
            bool last = index % Packets == Packets - 1;
            _ = sender.TrySendRtp(
                96,
                SenderVideo,
                (uint)(index / Packets) * 3000,
                last,
                Payload(index),
                last
                    ? new RtpExtensionValues(
                        AbsoluteCaptureTimeNtp: sender.NtpNow,
                        VideoTiming: default(VideoTiming)
                    )
                    : default
            );

            // Deliberate: spaces the packets of a frame, so a retransmission arrives before the repair.
            await Task.Delay(
                TimeSpan.FromMilliseconds(8),
                TimeProvider.System,
                TestContext.CancellationToken
            );
        }

        // Deliberate: a drain window; nothing signals that the last repairs have arrived.
        await Task.Delay(
            TimeSpan.FromMilliseconds(500),
            TimeProvider.System,
            TestContext.CancellationToken
        );
        double recovered = meters.Sum("streamtransport.webrtc.fec.packets", "recovered");
        TestContext.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"dropped {dropped.Count}, arrived after all {dropped.Keys.Count(arrived.ContainsKey)}, recovered from {sent.Sum("streamtransport.webrtc.fec.packets", "sent")} repairs {recovered}, retransmissions {retransmissionsSeen}"
            )
        );
        TestContext.WriteLine(
            string.Join(
                Environment.NewLine,
                logs.Messages.Where(static m =>
                    m.StartsWith("Loss repair", StringComparison.Ordinal)
                )
            )
        );
        Assert.IsEmpty(wrong, string.Join("; ", wrong.Take(5)));
        Assert.AreEqual(retransmits, retransmissionsSeen > 0);
        Assert.IsGreaterThan(0, recovered, "repairs recover dropped packets.");
    }

    // A packet's payload: its index, then bytes that follow from it.
    private static byte[] Payload(int index)
    {
        byte[] payload = new byte[700 + (index % 5 * 60)];
        new Random(index).NextBytes(payload);
        BinaryPrimitives.WriteInt32BigEndian(payload, index);
        return payload;
    }

    private static async Task ConnectAsync(PeerConnection a, PeerConnection b, SdpDescription offer)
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
        b.SetRemoteDescription(offer, SdpType.Offer);
        a.SetRemoteDescription(b.CreateAnswer(), SdpType.Answer);
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(30), TimeProvider.System);
    }
}
