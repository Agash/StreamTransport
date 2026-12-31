using System.Net;
using Agash.StreamTransport.WebRtc.Ice;

namespace Agash.StreamTransport.WebRtc.Tests;

[TestClass]
public sealed class IceCandidateTests
{
    [TestMethod]
    public void ComputePriority_MatchesRfc8445Formula()
    {
        // host, IPv6, component 1, first candidate: 2^24*126 + 2^8*65000 + (256-1).
        uint p = IceCandidate.ComputePriority(
            IceCandidateKind.Host,
            IPAddress.Parse("2001:db8::1"),
            1,
            index: 0
        );
        Assert.AreEqual((126u << 24) | (65000u << 8) | 255u, p);
    }

    [TestMethod]
    public void ComputePriority_Ipv6OutranksIpv4_ForSameType()
    {
        uint v6 = IceCandidate.ComputePriority(
            IceCandidateKind.Host,
            IPAddress.Parse("2001:db8::1"),
            1
        );
        uint v4 = IceCandidate.ComputePriority(
            IceCandidateKind.Host,
            IPAddress.Parse("192.0.2.1"),
            1
        );
        Assert.IsGreaterThan(v4, v6, "IPv6 host candidate must outrank IPv4 (IPv6-first).");
    }

    [TestMethod]
    public void ComputePriority_RanksByReach_GlobalIpv6First()
    {
        string[] order = ["2001:db8::1", "fd00::1", "192.0.2.1", "fe80::1", "169.254.0.1", "::1"];
        uint[] priorities =
        [
            .. order.Select(a =>
                IceCandidate.ComputePriority(IceCandidateKind.Host, IPAddress.Parse(a), 1, index: 5)
            ),
        ];

        for (int i = 1; i < priorities.Length; i++)
        {
            Assert.IsGreaterThanOrEqualTo(
                priorities[i],
                priorities[i - 1],
                $"{order[i - 1]} ranks at or above {order[i]}"
            );
        }

        Assert.IsGreaterThan(priorities[3], priorities[2], "IPv4 outranks link-local");
    }

    [TestMethod]
    [DataRow("2001:db8::1", "2001:db8::2", true)]
    [DataRow("2001:db8::1", "fe80::2", false)]
    [DataRow("fe80::1", "fe80::2", true)]
    [DataRow("192.0.2.1", "2001:db8::2", false)]
    [DataRow("127.0.0.1", "192.0.2.1", false)]
    public void CanReach_PairsOnlyWithinFamilyAndScope(
        string local,
        string remote,
        bool expected
    ) =>
        Assert.AreEqual(
            expected,
            IceCandidate.CanReach(IPAddress.Parse(local), IPAddress.Parse(remote))
        );

    // RFC 8421 section 3: an interface known to be less reliable gets the lower priority, whatever its family.
    [TestMethod]
    public void ComputePriority_TheUsersOrderComesBeforeTheFamily()
    {
        (string Address, int Rank)[] order =
        [
            ("2001:db8::1", 0),
            ("192.0.2.1", 0),
            ("2001:db8::2", 1),
            ("192.0.2.2", 1),
            ("192.0.2.3", 100),
            ("fe80::1", 0),
        ];
        uint[] priorities =
        [
            .. order.Select(static a =>
                IceCandidate.ComputePriority(
                    IceCandidateKind.Host,
                    IPAddress.Parse(a.Address),
                    1,
                    index: 5,
                    a.Rank
                )
            ),
        ];

        for (int i = 1; i < priorities.Length; i++)
        {
            Assert.IsGreaterThan(
                priorities[i],
                priorities[i - 1],
                $"{order[i - 1]} over {order[i]}"
            );
        }
    }

    [TestMethod]
    public void ComputePriority_HostOutranksReflexive()
    {
        uint host = IceCandidate.ComputePriority(
            IceCandidateKind.Host,
            IPAddress.Parse("192.0.2.1"),
            1
        );
        uint srflx = IceCandidate.ComputePriority(
            IceCandidateKind.ServerReflexive,
            IPAddress.Parse("192.0.2.1"),
            1
        );
        Assert.IsGreaterThan(srflx, host);
    }

    [TestMethod]
    public void ComputePairPriority_MatchesRfc8445Formula()
    {
        const uint G = 100,
            D = 200;
        ulong expected = ((ulong)Math.Min(G, D) << 32) + (2 * Math.Max(G, D)) + (G > D ? 1UL : 0UL);
        Assert.AreEqual(expected, IceCandidate.ComputePairPriority(G, D));
        Assert.AreEqual(
            expected,
            IceCandidate.ComputePairPriority(D, G) - 1,
            "the G>D tie-bit distinguishes the roles"
        );
    }

    [TestMethod]
    public void ToSdp_ThenTryParse_RoundTripsHostCandidate()
    {
        var candidate = new IceCandidate(
            "2-192.168.1.5",
            1,
            2130706431,
            new IPEndPoint(IPAddress.Parse("192.168.1.5"), 51556),
            IceCandidateKind.Host
        );
        string sdp = candidate.ToSdp();
        Assert.StartsWith("candidate:", sdp);
        Assert.Contains("typ host", sdp);

        Assert.IsTrue(IceCandidate.TryParse(sdp, out IceCandidate parsed));
        Assert.AreEqual(candidate.Foundation, parsed.Foundation);
        Assert.AreEqual(candidate.ComponentId, parsed.ComponentId);
        Assert.AreEqual(candidate.Priority, parsed.Priority);
        Assert.AreEqual(candidate.Endpoint, parsed.Endpoint);
        Assert.AreEqual(IceCandidateKind.Host, parsed.Kind);
    }

    [TestMethod]
    public void TryParse_SrflxWithRelatedAddress_RoundTrips()
    {
        const string Line =
            "candidate:3 1 udp 1694498815 203.0.113.7 54321 typ srflx raddr 192.168.1.5 rport 51556";
        Assert.IsTrue(IceCandidate.TryParse(Line, out IceCandidate c));
        Assert.AreEqual(IceCandidateKind.ServerReflexive, c.Kind);
        Assert.AreEqual(new IPEndPoint(IPAddress.Parse("203.0.113.7"), 54321), c.Endpoint);
        Assert.AreEqual(new IPEndPoint(IPAddress.Parse("192.168.1.5"), 51556), c.RelatedAddress);
        Assert.AreEqual(Line, c.ToSdp());
    }

    [TestMethod]
    public void TryParse_RejectsTcpAndMalformed()
    {
        Assert.IsFalse(
            IceCandidate.TryParse("candidate:1 1 tcp 2130706431 192.168.1.5 9 typ host", out _)
        );
        Assert.IsFalse(IceCandidate.TryParse("garbage", out _));
        Assert.IsFalse(IceCandidate.TryParse("candidate:1 1 udp 2130706431 192.168.1.5", out _));
    }

    [TestMethod]
    public void Credentials_Generate_MeetsEntropyAndCharset()
    {
        var a = IceCredentials.Generate();
        var b = IceCredentials.Generate();

        Assert.AreEqual(4, a.UsernameFragment.Length); // ≥ 24 bits
        Assert.AreEqual(22, a.Password.Length); // ≥ 128 bits
        Assert.AreNotEqual(a.Password, b.Password);
        Assert.IsTrue(
            (a.UsernameFragment + a.Password).All(static c =>
                char.IsLetterOrDigit(c) || c is '+' or '/'
            ),
            "ICE credentials must use only ICE-chars (ALPHA / DIGIT / '+' / '/')."
        );
        Assert.AreEqual("R:L", IceCredentials.CheckUsername("R", "L"));
    }
}
