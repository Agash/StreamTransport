using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Ice.Sockets;
using Agash.StreamTransport.WebRtc.Turn;

namespace Agash.StreamTransport.WebRtc.Tests;

// RFC 8656 section 15: the server copies the DSCP and ECN fields between the client's datagrams and the peer's, so the
// client's link sets them and reads them.
[TestClass]
public sealed class TurnConnectionTests(TestContext context)
{
    [TestMethod]
    [OSCondition(OperatingSystems.Linux | OperatingSystems.OSX | OperatingSystems.Windows)]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task Udp_CarriesTheEcnFieldBothWays()
    {
        using IIceSocket server = UdpIceSocketFactory.Bind(IPAddress.Loopback);
        using TurnConnection link = await ConnectAsync(server);
        IpMarking marking = new(DiffServCodepoint.Default, EcnCodepoint.Ect1);
        byte[] buffer = new byte[64];

        await link.SendAsync(new byte[] { 1 }, marking, context.CancellationToken);
        IceReceiveResult sent = await server.ReceiveAsync(buffer, context.CancellationToken);
        await server.SendAsync(
            new byte[] { 2, 3 },
            sent.RemoteEndPoint,
            marking,
            context.CancellationToken
        );
        (int length, byte trafficClass) = await link.ReceiveAsync(
            buffer,
            context.CancellationToken
        );

        Assert.AreEqual(marking.Value, sent.TrafficClass);
        Assert.AreEqual(2, length);
        Assert.AreEqual(marking.Value, trafficClass);
    }

    [TestMethod]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task Udp_DatagramsOfOthers_AreNotTheServers()
    {
        using IIceSocket server = UdpIceSocketFactory.Bind(IPAddress.Loopback);
        using IIceSocket other = UdpIceSocketFactory.Bind(IPAddress.Loopback);
        using TurnConnection link = await ConnectAsync(server);
        byte[] buffer = new byte[64];
        await link.SendAsync(new byte[] { 1 }, default, context.CancellationToken);
        IPEndPoint client = (
            await server.ReceiveAsync(buffer, context.CancellationToken)
        ).RemoteEndPoint;

        await other.SendAsync(new byte[] { 7, 7, 7 }, client, default, context.CancellationToken);
        await server.SendAsync(new byte[] { 2 }, client, default, context.CancellationToken);
        (int length, _) = await link.ReceiveAsync(buffer, context.CancellationToken);

        Assert.AreEqual(1, length);
        Assert.AreEqual(2, buffer[0]);
    }

    private Task<TurnConnection> ConnectAsync(IIceSocket server) =>
        TurnConnection.ConnectAsync(
            new TurnServer("server", server.LocalEndPoint.Port, TurnTransport.Udp, "u", "p"),
            server.LocalEndPoint,
            LocalLink.OnThisHost(IPAddress.Loopback),
            context.CancellationToken
        );
}
