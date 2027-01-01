using System.Net;
using System.Net.Sockets;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Ice.Sockets;

namespace Agash.StreamTransport.WebRtc.Tests;

// RFC 8445 section 5.1.1.2: each local address is paired with each TURN server, and the request leaves from it. The
// servers are documentation addresses (RFC 5737, RFC 3849): looking up a route sends nothing.
[TestClass]
public sealed class LocalLinkTests(TestContext context)
{
    private static readonly HashSet<IPAddress> _none = [];

    private static HashSet<IPAddress> Local =>
        [.. new UdpIceSocketFactory().GetLocalAddresses(includeLoopback: false)];

    [TestMethod]
    [DataRow("192.0.2.1")]
    [DataRow("2001:db8::1")]
    public void Toward_ARemoteServer_GivesOneLinkPerInterfaceTheSystemsChoiceFirst(string server)
    {
        var endpoint = new IPEndPoint(IPAddress.Parse(server), 3478);

        IReadOnlyList<LocalLink> links = Links(endpoint, _none);

        using var route = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        route.Connect(endpoint);
        var chosen = (IPEndPoint?)route.LocalEndPoint;
        Assert.IsNotNull(chosen);
        Assert.AreEqual(chosen.Address, links[0].Address);
        Assert.HasCount(links.Count, links.Select(static l => l.Interface).Distinct());
        Assert.IsTrue(links.All(static l => Local.Contains(l.Address)));
        foreach (LocalLink link in links)
        {
            LocalLink expected = LocalLink.InterfaceOf(link.Address) is (string name, int index)
                ? new LocalLink(link.Address, name, index)
                : LocalLink.OnThisHost(link.Address);
            Assert.AreEqual(expected, link);
        }
    }

    [TestMethod]
    public void Toward_AnInterfaceTheServerIsReachedFrom_LeavesItOut()
    {
        var endpoint = new IPEndPoint(IPAddress.Parse("192.0.2.1"), 3478);
        IReadOnlyList<LocalLink> all = Links(endpoint, _none);

        IReadOnlyList<LocalLink> others = Links(endpoint, [all[0].Address]);

        Assert.AreSequenceEqual([.. all.Skip(1)], others);
    }

    [TestMethod]
    public void Toward_NoAllowedAddress_GivesNone() =>
        Assert.IsEmpty(
            LocalLink.Toward(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 3478), _none, _none)
        );

    [TestMethod]
    public void Toward_AServerOnThisHost_NeedsNoAllowedAddress()
    {
        var endpoint = new IPEndPoint(IPAddress.Loopback, 3478);

        Assert.AreSequenceEqual(
            [LocalLink.OnThisHost(IPAddress.Loopback)],
            LocalLink.Toward(endpoint, _none, _none)
        );
        Assert.IsEmpty(
            LocalLink.Toward(endpoint, _none, new HashSet<IPAddress> { IPAddress.Loopback })
        );
    }

    [TestMethod]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task ConnectTcpAsync_LeavesFromTheLinksAddress()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var link = LocalLink.OnThisHost(IPAddress.Loopback);

        using Socket socket = await link.ConnectTcpAsync(
            (IPEndPoint)listener.LocalEndpoint,
            context.CancellationToken
        );

        var local = (IPEndPoint?)socket.LocalEndPoint;
        Assert.IsNotNull(local);
        Assert.AreEqual(IPAddress.Loopback, local.Address);
    }

    // Without a route, as in a container with no network, there is nothing to choose.
    private IReadOnlyList<LocalLink> Links(IPEndPoint server, HashSet<IPAddress> taken)
    {
        IReadOnlyList<LocalLink> links = LocalLink.Toward(server, Local, taken);
        foreach (LocalLink link in links)
        {
            context.WriteLine($"{link.Interface} {link.Address.AddressFamily}");
        }

        if (links.Count == 0 && taken.Count == 0)
        {
            Assert.Inconclusive($"No route to {server.AddressFamily}.");
        }

        return links;
    }
}
