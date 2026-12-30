using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Stun;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtcp;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;
using Agash.StreamTransport.WebRtc.Sdp;
using Agash.StreamTransport.WebRtc.Srtp;
using Agash.StreamTransport.WebRtc.Turn;
using Dtls.Core;

namespace Agash.StreamTransport.WebRtc.Tests;

[TestClass]
public sealed class IceCandidateParseTests
{
    [TestMethod]
    [DataRow("candidate:1 1 udp 2130706431 192.0.2.1 99999 typ host")]
    [DataRow("candidate:1 1 udp 2130706431 192.0.2.1 -1 typ host")]
    [DataRow("candidate:1 1 udp 1694498815 192.0.2.1 5000 typ srflx raddr 10.0.0.1 rport 70000")]
    public void TryParse_PortOutOfRange_IsRejected(string candidate) =>
        Assert.IsFalse(IceCandidate.TryParse(candidate, out _));
}
