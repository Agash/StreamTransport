using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.WebRtc.Ice;

namespace Agash.StreamTransport.WebRtc.Tests;

/// <summary>
/// The ICE local-address selector: an empty preference list gathers everything; otherwise an address is kept
/// only if it matches a selector by family keyword, literal IP, or NIC name/id/description. This is what lets a
/// host force IPv4/IPv6 or confine an IRL uplink to specific modems.
/// </summary>
[TestClass]
public sealed class LocalAddressFilterTests
{
    private static readonly IPAddress _v4 = IPAddress.Parse("192.168.1.50");
    private static readonly IPAddress _v6 = IPAddress.Parse("fe80::1");

    [TestMethod]
    public void EmptyPreferences_IncludesEverything()
    {
        Assert.IsTrue(LocalAddressFilter.Includes([], "Wi-Fi", "id0", "Intel Wi-Fi", _v4));
        Assert.IsTrue(LocalAddressFilter.Includes([], "Wi-Fi", "id0", "Intel Wi-Fi", _v6));
    }

    [TestMethod]
    public void FamilyKeyword_SelectsByFamily()
    {
        Assert.IsTrue(LocalAddressFilter.Includes(["ipv4"], "eth0", "id", "desc", _v4));
        Assert.IsFalse(LocalAddressFilter.Includes(["ipv4"], "eth0", "id", "desc", _v6));
        Assert.IsTrue(
            LocalAddressFilter.Includes(["IPv6"], "eth0", "id", "desc", _v6),
            "keyword is case-insensitive"
        );
        Assert.IsFalse(LocalAddressFilter.Includes(["ipv6"], "eth0", "id", "desc", _v4));
    }

    [TestMethod]
    public void LiteralIp_SelectsExactAddress()
    {
        Assert.IsTrue(LocalAddressFilter.Includes(["192.168.1.50"], "eth0", "id", "desc", _v4));
        Assert.IsFalse(LocalAddressFilter.Includes(["192.168.1.99"], "eth0", "id", "desc", _v4));
    }

    [TestMethod]
    public void NicName_SelectsByInterface()
    {
        // The IRL field-uplink case: keep only the two modems, drop Wi-Fi.
        ImmutableArray<string> modems = ["modem1", "modem2"];
        Assert.IsTrue(LocalAddressFilter.Includes(modems, "modem1", "id1", "Cellular 1", _v4));
        Assert.IsTrue(
            LocalAddressFilter.Includes(modems, "MODEM2", "id2", "Cellular 2", _v6),
            "NIC match is case-insensitive"
        );
        Assert.IsFalse(LocalAddressFilter.Includes(modems, "Wi-Fi", "idw", "Intel Wi-Fi", _v4));
    }

    [TestMethod]
    public void NicIdOrDescription_AlsoMatch()
    {
        Assert.IsTrue(
            LocalAddressFilter.Includes(["{GUID-ID}"], "eth0", "{GUID-ID}", "desc", _v4),
            "matches NIC id"
        );
        Assert.IsTrue(
            LocalAddressFilter.Includes(["Intel Wi-Fi 6E"], "wlan0", "id", "Intel Wi-Fi 6E", _v4),
            "matches NIC description"
        );
    }

    [TestMethod]
    public void MultipleSelectors_MatchIsUnion()
    {
        ImmutableArray<string> sel = ["ipv4", "modem2"];
        Assert.IsTrue(
            LocalAddressFilter.Includes(sel, "wlan0", "id", "desc", _v4),
            "matched by family"
        );
        Assert.IsTrue(
            LocalAddressFilter.Includes(sel, "modem2", "id", "desc", _v6),
            "matched by NIC name"
        );
        Assert.IsFalse(
            LocalAddressFilter.Includes(sel, "wlan0", "id", "desc", _v6),
            "matches neither"
        );
    }
}
