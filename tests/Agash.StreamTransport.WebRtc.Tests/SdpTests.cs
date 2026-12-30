using System.Security.Cryptography;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Sdp;
using Dtls.Core;

namespace Agash.StreamTransport.WebRtc.Tests;

[TestClass]
public sealed class SdpTests
{
    [TestMethod]
    public void Write_ProducesRequiredWebRtcAttributes()
    {
        string sdp = SdpWriter.Write(SampleOffer());

        Assert.Contains("a=group:BUNDLE 0 1", sdp);
        Assert.Contains("m=audio 9 UDP/TLS/RTP/SAVPF 111", sdp);
        Assert.Contains("m=video 9 UDP/TLS/RTP/SAVPF 96", sdp);
        Assert.Contains("a=rtcp-mux", sdp);
        Assert.Contains("a=ice-ufrag:abcd", sdp);
        Assert.Contains("a=ice-pwd:0123456789abcdef0123456789", sdp);
        Assert.Contains("a=fingerprint:sha-256 ", sdp);
        Assert.Contains("a=setup:actpass", sdp);
        Assert.Contains("a=mid:0", sdp);
        Assert.Contains("a=mid:1", sdp);
        Assert.Contains("a=rtpmap:111 opus/48000/2", sdp);
        Assert.Contains("a=rtpmap:96 H264/90000", sdp);
        Assert.Contains("a=rtcp-fb:96 nack pli", sdp);
        Assert.Contains("a=fmtp:96 profile-level-id=42e01f;packetization-mode=1", sdp);
    }

    // RFC 9143 section 7.3, RFC 8866 section 5.14: a rejected section leaves the BUNDLE group and still
    // lists a format.
    [TestMethod]
    public void Write_RejectedSection_LeavesTheBundleAndListsAFormat()
    {
        SdpDescription offer = SampleOffer();
        SdpDescription answer = offer with
        {
            Media = [offer.Media[0], offer.Media[1] with { Rejected = true, Codecs = [] }],
            BundleGroup = ["0"],
        };

        string sdp = SdpWriter.Write(answer);

        Assert.Contains("a=group:BUNDLE 0\r\n", sdp);
        Assert.Contains("m=video 0 UDP/TLS/RTP/SAVPF 0\r\n", sdp);
    }

    // RFC 9725 section 4.4.1 and 4.4.2: muxed RTCP only, and every sent track in one media stream.
    [TestMethod]
    public void Write_DeclaresMuxOnlyAndTheMediaStream()
    {
        SdpDescription offer = SampleOffer();
        string sdp = SdpWriter.Write(
            offer with
            {
                Media =
                [
                    offer.Media[0] with
                    {
                        MediaStreamId = "s1",
                        TrackId = "s1-0",
                    },
                    offer.Media[1] with
                    {
                        MediaStreamId = "s1",
                        TrackId = "s1-1",
                    },
                ],
            }
        );

        Assert.Contains("a=rtcp-mux-only", sdp);
        Assert.Contains("a=msid:s1 s1-0", sdp);
        Assert.Contains("a=msid:s1 s1-1", sdp);
    }

    // A browser hiding its host address writes an mDNS name (RFC 8839 section 5.1): kept aside, as written.
    [TestMethod]
    public void Parse_MdnsCandidate_IsKeptAsIgnored()
    {
        const string Mdns =
            "candidate:1 1 udp 2122260223 5f2c3a8e-1b2d-4c5e-9f00-0123456789ab.local 54321 typ host";
        string sdp = SdpWriter
            .Write(SampleOffer())
            .Replace("a=mid:0\r\n", $"a=mid:0\r\na={Mdns}\r\n", StringComparison.Ordinal);

        Assert.IsTrue(SdpReader.TryParse(sdp, out SdpDescription? read));
        Assert.AreSequenceEqual([Mdns], [.. read.Media[0].IgnoredCandidates]);
        Assert.IsFalse(read.Media[0].Candidates.Any(static c => c.Endpoint.Port == 54321));
    }

    // RFC 8839 section 5.6: ice-options at session level apply to every section; a media-level line wins.
    [TestMethod]
    public void IceOptions_AreReadAtSessionOrMediaLevel_AndWritten()
    {
        string written = SdpWriter.Write(
            SampleOffer() with
            {
                Media = [SampleOffer().Media[0] with { IceOptions = IceOptions.Supported }],
            }
        );
        Assert.Contains("a=ice-options:trickle ice2 renomination", written);

        string sessionLevel = written
            .Replace("a=ice-options:trickle ice2 renomination\r\n", "", StringComparison.Ordinal)
            .Replace("m=", "a=ice-options:ice2 renomination\r\nm=", StringComparison.Ordinal);
        Assert.IsTrue(SdpReader.TryParse(sessionLevel, out SdpDescription? read));
        Assert.AreEqual(IceOptions.Ice2 | IceOptions.Renomination, read.Media[0].IceOptions);
    }

    // RFC 3551 section 6: a static payload type needs no a=rtpmap.
    [TestMethod]
    public void Parse_StaticPayloadTypeWithoutRtpmap_IsKept()
    {
        string sdp = SdpWriter
            .Write(SampleOffer())
            .Replace(
                "m=audio 9 UDP/TLS/RTP/SAVPF 111",
                "m=audio 9 UDP/TLS/RTP/SAVPF 111 0",
                StringComparison.Ordinal
            );

        Assert.IsTrue(SdpReader.TryParse(sdp, out SdpDescription? read));
        SdpCodec pcmu = read.Media[0].Codecs.Single(static c => c.PayloadType == 0);
        Assert.AreEqual("PCMU", pcmu.EncodingName);
        Assert.AreEqual(8000, pcmu.ClockRate);
    }

    [TestMethod]
    public void WriteThenParse_RoundTrips()
    {
        SdpDescription original = SampleOffer();
        string text = SdpWriter.Write(original);

        Assert.IsTrue(SdpReader.TryParse(text, out SdpDescription? parsed));
        Assert.HasCount(2, parsed.Media);

        SdpMediaDescription audio = parsed.Media[0];
        Assert.AreEqual(SdpMediaKind.Audio, audio.Kind);
        Assert.AreEqual("0", audio.Mid);
        Assert.AreEqual("abcd", audio.IceUfrag);
        Assert.AreEqual(SdpSetup.ActPass, audio.Setup);
        Assert.IsTrue(audio.RtcpMux);
        Assert.HasCount(1, audio.Codecs);
        Assert.AreEqual(111, audio.Codecs[0].PayloadType);
        Assert.AreEqual("opus", audio.Codecs[0].EncodingName);
        Assert.AreEqual(48000, audio.Codecs[0].ClockRate);
        Assert.AreEqual(2, audio.Codecs[0].Channels);

        SdpMediaDescription video = parsed.Media[1];
        Assert.AreEqual("H264", video.Codecs[0].EncodingName);
        Assert.Contains("nack pli", video.Codecs[0].RtcpFeedback);
        Assert.AreEqual(original.Media[1].Fingerprints[0], video.Fingerprints[0]);
    }

    [TestMethod]
    public void Parse_SessionLevelFingerprintAndIce_InheritedByMedia()
    {
        // Chrome-style: ICE creds + fingerprint at session level, applied to each m-section.
        const string Sdp =
            "v=0\r\no=- 1 2 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\n"
            + "a=group:BUNDLE 0\r\n"
            + "a=ice-ufrag:sess\r\na=ice-pwd:sesspasswordsesspassword00\r\n"
            + "a=fingerprint:sha-256 00:01:02:03:04:05:06:07:08:09:0A:0B:0C:0D:0E:0F:10:11:12:13:14:15:16:17:18:19:1A:1B:1C:1D:1E:1F\r\n"
            + "m=audio 9 UDP/TLS/RTP/SAVPF 111\r\nc=IN IP4 0.0.0.0\r\n"
            + "a=rtcp-mux\r\na=setup:active\r\na=mid:0\r\na=sendrecv\r\n"
            + "a=rtpmap:111 opus/48000/2\r\n";

        Assert.IsTrue(SdpReader.TryParse(Sdp, out SdpDescription? parsed));
        SdpMediaDescription audio = parsed.Media[0];
        Assert.AreEqual("sess", audio.IceUfrag);
        Assert.AreEqual("sesspasswordsesspassword00", audio.IcePwd);
        Assert.AreEqual(HashAlgorithmName.SHA256, audio.Fingerprints[0].Algorithm);
        Assert.AreEqual(SdpSetup.Active, audio.Setup);
        Assert.AreEqual(111, audio.Codecs[0].PayloadType);
    }

    // RFC 8866 section 6.7: a direction at session level holds for the media descriptions that state none.
    // RFC 8840 section 8.1: end-of-candidates at session level holds for the whole session.
    [TestMethod]
    public void Parse_SessionLevelDirectionAndEndOfCandidates_HoldForMediaWithoutTheirOwn()
    {
        const string Sdp =
            "v=0\r\no=- 1 2 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\n"
            + "a=sendonly\r\na=end-of-candidates\r\n"
            + "a=ice-ufrag:sess\r\na=ice-pwd:sesspasswordsesspassword00\r\n"
            + "a=fingerprint:sha-256 00:01:02:03:04:05:06:07:08:09:0A:0B:0C:0D:0E:0F:10:11:12:13:14:15:16:17:18:19:1A:1B:1C:1D:1E:1F\r\n"
            + "m=audio 9 UDP/TLS/RTP/SAVPF 111\r\na=mid:0\r\na=rtpmap:111 opus/48000/2\r\n"
            + "m=video 9 UDP/TLS/RTP/SAVPF 96\r\na=mid:1\r\na=inactive\r\na=rtpmap:96 H264/90000\r\n";

        Assert.IsTrue(SdpReader.TryParse(Sdp, out SdpDescription? parsed));
        Assert.AreEqual(SdpDirection.SendOnly, parsed.Media[0].Direction);
        Assert.AreEqual(SdpDirection.Inactive, parsed.Media[1].Direction);
        Assert.IsTrue(parsed.Media[0].EndOfCandidates);
        Assert.IsTrue(parsed.Media[1].EndOfCandidates);
    }

    [TestMethod]
    public void WriteThenParse_MultipleCodecsPerMLine_PreservesAllInPreferenceOrder()
    {
        // The registry-driven negotiation offers several codecs per m-line, each with its own dynamic payload
        // type, fmtp, and rtcp-fb. The wire format must round-trip all of them, in order.
        var fingerprint = new DtlsFingerprint(
            HashAlgorithmName.SHA256,
            [.. SHA256.HashData([0x0A, 0x0B, 0x0C, 0x0D])]
        );
        var offer = new SdpDescription
        {
            Media =
            [
                new SdpMediaDescription
                {
                    Kind = SdpMediaKind.Video,
                    Mid = "0",
                    Codecs =
                    [
                        new SdpCodec(
                            96,
                            "H265",
                            90000,
                            Channels: null,
                            FormatParameters: null,
                            ["nack", "nack pli"]
                        ),
                        new SdpCodec(
                            98,
                            "AV1",
                            90000,
                            Channels: null,
                            "level-idx=5",
                            ["nack", "nack pli"]
                        ),
                        new SdpCodec(
                            100,
                            "H264",
                            90000,
                            Channels: null,
                            "packetization-mode=1",
                            ["nack"]
                        ),
                    ],
                    IceUfrag = "uf",
                    IcePwd = "pwdpwdpwdpwdpwdpwdpwdpwd00",
                    Fingerprints = [fingerprint],
                    Ssrc = 0xABCDEF01,
                    Cname = "st",
                },
            ],
        };

        string text = SdpWriter.Write(offer);
        Assert.Contains("m=video 9 UDP/TLS/RTP/SAVPF 96 98 100", text);

        Assert.IsTrue(SdpReader.TryParse(text, out SdpDescription? parsed));
        IReadOnlyList<SdpCodec> codecs = parsed.Media[0].Codecs;
        Assert.HasCount(3, codecs);
        Assert.AreEqual((96, "H265"), (codecs[0].PayloadType, codecs[0].EncodingName));
        Assert.AreEqual((98, "AV1"), (codecs[1].PayloadType, codecs[1].EncodingName));
        Assert.AreEqual((100, "H264"), (codecs[2].PayloadType, codecs[2].EncodingName));
        Assert.AreEqual("level-idx=5", codecs[1].FormatParameters);
        Assert.Contains("nack", codecs[2].RtcpFeedback);
    }

    [TestMethod]
    public void Parse_NoFingerprint_FailsAsJsepRequires()
    {
        const string Sdp =
            "v=0\r\no=- 1 2 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\n"
            + "m=audio 9 UDP/TLS/RTP/SAVPF 111\r\na=ice-ufrag:x\r\na=ice-pwd:y\r\na=mid:0\r\n"
            + "a=rtpmap:111 opus/48000/2\r\n";

        Assert.IsFalse(SdpReader.TryParse(Sdp, out _));
    }

    private static SdpDescription SampleOffer()
    {
        var fingerprint = new DtlsFingerprint(
            HashAlgorithmName.SHA256,
            [.. SHA256.HashData([0x01, 0x02, 0x03, 0x04])]
        );
        return new SdpDescription
        {
            BundleGroup = ["0", "1"],
            Media =
            [
                new SdpMediaDescription
                {
                    Kind = SdpMediaKind.Audio,
                    Mid = "0",
                    RtcpMuxOnly = true,
                    Codecs =
                    [
                        new SdpCodec(111, "opus", 48000, 2, "minptime=10;useinbandfec=1", []),
                    ],
                    IceUfrag = "abcd",
                    IcePwd = "0123456789abcdef0123456789",
                    Fingerprints = [fingerprint],
                    Setup = SdpSetup.ActPass,
                    Ssrc = 0x11223344,
                    Cname = "st",
                },
                new SdpMediaDescription
                {
                    Kind = SdpMediaKind.Video,
                    Mid = "1",
                    RtcpMuxOnly = true,
                    Codecs =
                    [
                        new SdpCodec(
                            96,
                            "H264",
                            90000,
                            Channels: null,
                            "profile-level-id=42e01f;packetization-mode=1",
                            ["nack", "nack pli", "goog-remb"]
                        ),
                    ],
                    IceUfrag = "abcd",
                    IcePwd = "0123456789abcdef0123456789",
                    Fingerprints = [fingerprint],
                    Setup = SdpSetup.ActPass,
                    Ssrc = 0x55667788,
                    Cname = "st",
                },
            ],
        };
    }
}
