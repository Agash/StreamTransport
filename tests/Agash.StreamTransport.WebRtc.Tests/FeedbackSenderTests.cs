using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Sdp;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.WebRtc.Tests;

// RFC 8108 section 5.2: feedback about RTP data goes out from the SSRC of the local media section that
// receives that data.
[TestClass]
public sealed class FeedbackSenderTests
{
    private static readonly RtcCertificate _certificate = RtcCertificate.Generate();

    private static readonly SdpCodec _opus = new(111, "opus", 48000, 2, FormatParameters: null, []);

    private static readonly SdpCodec _h264 = new(
        96,
        "H264",
        90000,
        Channels: null,
        "packetization-mode=1",
        ["nack", "nack pli"]
    );

    [TestMethod]
    public async Task FeedbackSource_EachRemoteStream_IsTheLocalSsrcOfItsSection()
    {
        InMemoryIceNetwork network = new();
        await using PeerConnection offerer = Peer(network, "10.0.0.1", 0x0000_A001, 0x0000_B001);
        await using PeerConnection answerer = Peer(network, "10.0.0.2", 0x0000_A002, 0x0000_B002);

        answerer.SetRemoteDescription(offerer.CreateOffer(), SdpType.Offer);
        _ = answerer.CreateAnswer();
        StreamSections sections = new(
            new LocalStreams(Lines(0x0000_A002, 0x0000_B002)),
            NullLogger.Instance
        );
        sections.Apply(answerer.Agreement);

        Assert.AreEqual(0x0000_A002u, sections.FeedbackSource(0x0000_A001));
        Assert.AreEqual(0x0000_B002u, sections.FeedbackSource(0x0000_B001));
        Assert.AreEqual(
            0x0000_A002u,
            sections.FeedbackSource(0x1234_5678),
            "a stream it cannot place takes the session's SSRC"
        );
    }

    // A collision moves the section's stream to another SSRC (RFC 3550 section 8.2), and feedback goes out from that.
    [TestMethod]
    public async Task FeedbackSource_AfterACollision_IsTheSsrcOnTheWire()
    {
        InMemoryIceNetwork network = new();
        await using PeerConnection offerer = Peer(network, "10.0.0.1", 0x0000_A001, 0x0000_B001);
        await using PeerConnection answerer = Peer(network, "10.0.0.2", 0x0000_A002, 0x0000_B002);
        answerer.SetRemoteDescription(offerer.CreateOffer(), SdpType.Offer);
        _ = answerer.CreateAnswer();
        LocalStreams streams = new(Lines(0x0000_A002, 0x0000_B002));
        StreamSections sections = new(streams, NullLogger.Instance);
        sections.Apply(answerer.Agreement);

        Assert.IsTrue(streams.TryReplace(0x0000_B002, static _ => false, out uint replacement));
        sections.OnLocalSsrcChanged();

        Assert.AreEqual(replacement, sections.FeedbackSource(0x0000_B001));
        Assert.AreEqual(0x0000_A002u, sections.FeedbackSource(0x0000_A001));
    }

    private static ImmutableArray<MediaLine> Lines(uint audio, uint video) =>
        [
            new MediaLine("0", SdpMediaKind.Audio, audio, [_opus]),
            new MediaLine("1", SdpMediaKind.Video, video, [_h264]),
        ];

    private static PeerConnection Peer(
        InMemoryIceNetwork network,
        string address,
        uint audio,
        uint video
    ) =>
        new(
            new PeerConnectionOptions
            {
                SocketFactory = network.Factory(IPAddress.Parse(address)),
                Media = Lines(audio, video),
            },
            _certificate
        );
}
