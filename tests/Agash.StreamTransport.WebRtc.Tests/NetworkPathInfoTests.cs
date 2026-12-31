using System.Collections.Immutable;
using System.Net;

namespace Agash.StreamTransport.WebRtc.Tests;

/// <summary>What the network monitor takes for a change.</summary>
[TestClass]
public sealed class NetworkPathInfoTests
{
    private static readonly IPAddress _home = IPAddress.Parse("192.168.1.20");
    private static readonly IPAddress _venue = IPAddress.Parse("10.4.0.7");

    [TestMethod]
    public void Equals_SameInterfaceOnAnotherNetwork_IsFalse() =>
        Assert.AreNotEqual(Wifi(_home), Wifi(_venue));

    [TestMethod]
    public void Equals_AddressGained_IsFalse() =>
        Assert.AreNotEqual(Wifi(_home), Wifi(_home, _venue));

    [TestMethod]
    public void Equals_SameAddressesInAnotherOrder_IsTrue()
    {
        Assert.AreEqual(Wifi(_home, _venue), Wifi(_venue, _home));
        Assert.AreEqual(Wifi(_home, _venue).GetHashCode(), Wifi(_venue, _home).GetHashCode());
    }

    [TestMethod]
    public void Start_ListsTheLoopbackAddress_WithoutRaisingAChange()
    {
        using NetworkChangeMonitor monitor = new();
        int raised = 0;
        monitor.NetworksChanged += (_, _) => raised++;
        monitor.Start();
        Assert.AreEqual(0, raised, "what is there at the start is no change");
        Assert.IsTrue(monitor.Current.Any(p => p.Addresses.Contains(IPAddress.Loopback)));
    }

    private static NetworkPathInfo Wifi(params ImmutableArray<IPAddress> addresses) =>
        new("1", "wlan0", NetworkAdapterType.Wifi, addresses);
}
