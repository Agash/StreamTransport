using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.WebRtc.Ice;

namespace Agash.StreamTransport.WebRtc.Tests;

/// <summary>
/// The addresses ICE uses and their order: an empty list takes every address; otherwise an address counts from the
/// first entry it matches, by family keyword, literal IP, or interface name, id or description.
/// </summary>
[TestClass]
public sealed class LocalAddressOrderTests
{
    private static readonly IPAddress _v4 = IPAddress.Parse("192.168.1.50");
    private static readonly IPAddress _v6 = IPAddress.Parse("fe80::1");

    [TestMethod]
    public void EmptyList_TakesEverything()
    {
        Assert.IsNotNull(LocalAddressOrder.RankOf([], "Wi-Fi", "id0", "Intel Wi-Fi", _v4));
        Assert.IsNotNull(LocalAddressOrder.RankOf([], "Wi-Fi", "id0", "Intel Wi-Fi", _v6));
    }

    [TestMethod]
    public void FamilyKeyword_SelectsByFamily()
    {
        Assert.IsNotNull(LocalAddressOrder.RankOf(["ipv4"], "eth0", "id", "desc", _v4));
        Assert.IsNull(LocalAddressOrder.RankOf(["ipv4"], "eth0", "id", "desc", _v6));
        Assert.IsNotNull(
            LocalAddressOrder.RankOf(["IPv6"], "eth0", "id", "desc", _v6),
            "keyword is case-insensitive"
        );
        Assert.IsNull(LocalAddressOrder.RankOf(["ipv6"], "eth0", "id", "desc", _v4));
    }

    [TestMethod]
    public void LiteralIp_SelectsExactAddress()
    {
        Assert.IsNotNull(LocalAddressOrder.RankOf(["192.168.1.50"], "eth0", "id", "desc", _v4));
        Assert.IsNull(LocalAddressOrder.RankOf(["192.168.1.99"], "eth0", "id", "desc", _v4));
    }

    [TestMethod]
    public void NicName_SelectsByInterface()
    {
        // The IRL field-uplink case: keep only the two modems, drop Wi-Fi.
        ImmutableArray<string> modems = ["modem1", "modem2"];
        Assert.IsNotNull(LocalAddressOrder.RankOf(modems, "modem1", "id1", "Cellular 1", _v4));
        Assert.IsNotNull(
            LocalAddressOrder.RankOf(modems, "MODEM2", "id2", "Cellular 2", _v6),
            "NIC match is case-insensitive"
        );
        Assert.IsNull(LocalAddressOrder.RankOf(modems, "Wi-Fi", "idw", "Intel Wi-Fi", _v4));
    }

    [TestMethod]
    public void NicIdOrDescription_AlsoMatch()
    {
        Assert.IsNotNull(
            LocalAddressOrder.RankOf(["{GUID-ID}"], "eth0", "{GUID-ID}", "desc", _v4),
            "matches NIC id"
        );
        Assert.IsNotNull(
            LocalAddressOrder.RankOf(["Intel Wi-Fi 6E"], "wlan0", "id", "Intel Wi-Fi 6E", _v4),
            "matches NIC description"
        );
    }

    [TestMethod]
    public void SeveralSelectors_TakeWhatAnyMatches()
    {
        ImmutableArray<string> sel = ["ipv4", "modem2"];
        Assert.IsNotNull(
            LocalAddressOrder.RankOf(sel, "wlan0", "id", "desc", _v4),
            "matched by family"
        );
        Assert.IsNotNull(
            LocalAddressOrder.RankOf(sel, "modem2", "id", "desc", _v6),
            "matched by NIC name"
        );
        Assert.IsNull(LocalAddressOrder.RankOf(sel, "wlan0", "id", "desc", _v6), "matches neither");
    }

    [TestMethod]
    public void SeveralSelectors_TheFirstMatchIsThePlace()
    {
        ImmutableArray<string> order = ["modem1", "modem2", "ipv4"];
        Assert.AreEqual(0, LocalAddressOrder.RankOf(order, "modem1", "id", "desc", _v4));
        Assert.AreEqual(1, LocalAddressOrder.RankOf(order, "modem2", "id", "desc", _v6));
        Assert.AreEqual(2, LocalAddressOrder.RankOf(order, "wlan0", "id", "desc", _v4));
    }
}
