using System.Net;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Tests;

// RFC 9429 section 5.2.3.1: an ICE restart is an ordinary offer with new credentials, so everything a subsequent offer
// keeps (section 5.2.2) stays.
[TestClass]
public sealed class IceRestartOfferTests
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
    public async Task RestartIce_KeepsTheSessionAndItsBundle()
    {
        InMemoryIceNetwork network = new();
        await using PeerConnection offerer = Peer(network, "10.0.0.1", 0xA1, 0xB1);
        await using PeerConnection answerer = Peer(network, "10.0.0.2", 0xA2, 0xB2);
        SdpDescription first = offerer.CreateOffer();
        answerer.SetRemoteDescription(first, SdpType.Offer);
        offerer.SetRemoteDescription(answerer.CreateAnswer(), SdpType.Answer);

        SdpDescription restart = offerer.RestartIce();

        Assert.AreEqual(first.SessionId, restart.SessionId);
        Assert.AreEqual(first.SessionVersion + 1, restart.SessionVersion);
        Assert.IsNotNull(restart.BundleGroup);
        Assert.AreSequenceEqual(["0", "1"], restart.BundleGroup.Value);
        Assert.AreNotEqual(first.TransportSection.IceUfrag, restart.TransportSection.IceUfrag);
        Assert.AreNotEqual(first.TransportSection.IcePwd, restart.TransportSection.IcePwd);
    }

    // A peer with one transport rejects sections outside the BUNDLE group, so a restart without it would end the video.
    [TestMethod]
    public async Task RestartIce_AnswererKeepsEverySection()
    {
        InMemoryIceNetwork network = new();
        await using PeerConnection offerer = Peer(network, "10.0.0.1", 0xA1, 0xB1);
        await using PeerConnection answerer = Peer(network, "10.0.0.2", 0xA2, 0xB2);
        answerer.SetRemoteDescription(offerer.CreateOffer(), SdpType.Offer);
        SdpDescription first = answerer.CreateAnswer();
        offerer.SetRemoteDescription(first, SdpType.Answer);

        answerer.SetRemoteDescription(offerer.RestartIce(), SdpType.Offer);
        SdpDescription second = answerer.CreateAnswer();
        offerer.SetRemoteDescription(second, SdpType.Answer);

        Assert.IsTrue(second.Media.All(static m => !m.Rejected));
        Assert.HasCount(2, answerer.NegotiatedMedia);
        Assert.HasCount(2, offerer.NegotiatedMedia);
        Assert.AreNotEqual(
            first.TransportSection.IceUfrag,
            second.TransportSection.IceUfrag,
            "the answerer restarts too"
        );
    }

    // RFC 9143 section 7.1.3: the tagged section carries the transport, here the second one; the first repeats nothing of
    // it. A restart shows in the tagged section's credentials (RFC 8839 section 4.4.1.1.1).
    [TestMethod]
    public async Task RestartOffer_TheTaggedSectionIsNotTheFirst_TheAnswererRestarts()
    {
        InMemoryIceNetwork network = new();
        await using PeerConnection offerer = Peer(network, "10.0.0.1", 0xA1, 0xB1);
        await using PeerConnection answerer = Peer(network, "10.0.0.2", 0xA2, 0xB2);
        SdpDescription offer = Retagged(offerer.CreateOffer());
        answerer.SetRemoteDescription(offer, SdpType.Offer);
        SdpDescription first = answerer.CreateAnswer();
        offerer.SetRemoteDescription(first, SdpType.Answer);

        answerer.SetRemoteDescription(offer, SdpType.Offer);
        SdpDescription same = answerer.CreateAnswer();
        answerer.SetRemoteDescription(Retagged(offerer.RestartIce()), SdpType.Offer);
        SdpDescription restarted = answerer.CreateAnswer();

        Assert.AreEqual(first.TransportSection.IceUfrag, same.TransportSection.IceUfrag);
        Assert.AreNotEqual(first.TransportSection.IceUfrag, restarted.TransportSection.IceUfrag);
    }

    // The same offer with its second section tagged and the first without the transport's credentials.
    private static SdpDescription Retagged(SdpDescription offer) =>
        offer with
        {
            BundleGroup = ["1", "0"],
            Media =
            [
                offer.Media[0] with
                {
                    IceUfrag = string.Empty,
                    IcePwd = string.Empty,
                },
                offer.Media[1],
            ],
        };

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
                Media =
                [
                    new MediaLine("0", SdpMediaKind.Audio, audio, [_opus]),
                    new MediaLine("1", SdpMediaKind.Video, video, [_h264]),
                ],
            },
            _certificate
        );
}
