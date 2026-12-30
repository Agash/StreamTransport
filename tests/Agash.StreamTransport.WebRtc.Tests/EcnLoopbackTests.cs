using System.Net;
using System.Net.Sockets;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Ice.Sockets;

namespace Agash.StreamTransport.WebRtc.Tests;

/// <summary>
/// Verifies the native ECN socket path on the current OS for both address families (RFC 3168 section 5): the
/// sender marks the datagram and the receiver must read exactly that mark back from the control message. This
/// catches platform-specific struct-layout, option-number, control-message and source-address parsing mistakes
/// per family.
/// </summary>
[TestClass]
public sealed class EcnLoopbackTests
{
    public TestContext TestContext { get; set; }

    [TestMethod]
    [DataRow(false, (byte)0x01, DisplayName = "IPv4 ECT(1)")]
    [DataRow(false, (byte)0x02, DisplayName = "IPv4 ECT(0)")]
    [DataRow(true, (byte)0x01, DisplayName = "IPv6 ECT(1)")]
    [DataRow(true, (byte)0x02, DisplayName = "IPv6 ECT(0)")]
    [Timeout(10_000, CooperativeCancellation = true)]
    public Task NativeSocket_ReadsBackEctCodepoint(bool ipv6, byte codepoint) =>
        SendAndReadBackAsync(ipv6, codepoint);

    // Only the network marks CE; Windows refuses to send it, so a host can make it only on Linux and macOS.
    [TestMethod]
    [OSCondition(OperatingSystems.Linux | OperatingSystems.OSX)]
    [DataRow(false, DisplayName = "IPv4 CE")]
    [DataRow(true, DisplayName = "IPv6 CE")]
    [Timeout(10_000, CooperativeCancellation = true)]
    public Task NativeSocket_ReadsBackCe(bool ipv6) => SendAndReadBackAsync(ipv6, 0x03);

    // Each datagram carries its own mark (RFC 6679 section 7.3.1: media may be ECT while RTCP, STUN and DTLS
    // on the same socket are not), so marks set one after another on one socket arrive as sent.
    [TestMethod]
    [OSCondition(OperatingSystems.Linux | OperatingSystems.OSX | OperatingSystems.Windows)]
    [DataRow(false, DisplayName = "IPv4")]
    [DataRow(true, DisplayName = "IPv6")]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task NativeSocket_MarksEachDatagramOnItsOwn(bool ipv6)
    {
        IPAddress loopback = ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        if (ipv6 && !Socket.OSSupportsIPv6)
        {
            Assert.Inconclusive("IPv6 is not available on this host.");
        }

        using var rxRaw = new Socket(loopback.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        rxRaw.Bind(new IPEndPoint(loopback, 0));
        using var rx = new EcnUdpSocket(rxRaw);
        using var tx = new Socket(loopback.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        tx.Bind(new IPEndPoint(loopback, 0));

        using var sender = NativeDatagrams.Of(tx);

        byte[] marks = [0x01, 0x00, 0x02, 0x00, 0x01];
        for (int i = 0; i < marks.Length; i++)
        {
            sender.Send([(byte)i], rx.LocalEndPoint, marks[i]);
        }

        byte[] buffer = new byte[2048];
        for (int i = 0; i < marks.Length; i++)
        {
            IceReceiveResult result = await rx.ReceiveAsync(buffer, CancellationToken.None)
                .AsTask()
                .WaitAsync(
                    TimeSpan.FromSeconds(5),
                    TimeProvider.System,
                    TestContext.CancellationToken
                );
            Assert.AreEqual(marks[buffer[0]], result.Ecn, $"datagram {buffer[0]}");
        }
    }

    // RFC 8837: each datagram carries its whole traffic class, the DSCP beside the ECN bits, and is read back
    // the same way; a DSCP alone goes out through the native call too.
    [TestMethod]
    [DataRow(false, (byte)((46 << 2) | 0x01), DisplayName = "IPv4 EF with ECT(1)")]
    [DataRow(false, (byte)((34 << 2) | 0x02), DisplayName = "IPv4 AF41 with ECT(0)")]
    [DataRow(false, (byte)(38 << 2), DisplayName = "IPv4 AF43 alone")]
    [DataRow(true, (byte)((46 << 2) | 0x01), DisplayName = "IPv6 EF with ECT(1)")]
    [DataRow(true, (byte)(36 << 2), DisplayName = "IPv6 AF42 alone")]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task NativeSocket_ReadsBackTheWholeTrafficClass(bool ipv6, byte trafficClass)
    {
        IPAddress loopback = ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        if (ipv6 && !Socket.OSSupportsIPv6)
        {
            Assert.Inconclusive("IPv6 is not available on this host.");
        }

        if (OperatingSystem.IsWindows() && !WindowsDatagrams.MarksDatagrams)
        {
            Assert.Inconclusive("This Windows takes no DSCP with a datagram.");
        }

        using var rxRaw = new Socket(loopback.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        rxRaw.Bind(new IPEndPoint(loopback, 0));
        using var rx = new EcnUdpSocket(rxRaw);
        using var tx = new Socket(loopback.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        tx.Bind(new IPEndPoint(loopback, 0));

        using var sender = NativeDatagrams.Of(tx);
        sender.Send([1, 2, 3], rx.LocalEndPoint, trafficClass);

        IceReceiveResult result = await rx.ReceiveAsync(new byte[2048], CancellationToken.None)
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, TestContext.CancellationToken);
        Assert.AreEqual(trafficClass, result.TrafficClass);
    }

    // The receive blocks in the system's own call, which closing the socket has to end.
    [TestMethod]
    [DataRow(false, DisplayName = "IPv4")]
    [DataRow(true, DisplayName = "IPv6")]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task Dispose_WhileReceiving_EndsTheReceive(bool ipv6)
    {
        IPAddress loopback = ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        using var raw = new Socket(loopback.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        raw.Bind(new IPEndPoint(loopback, 0));
        var socket = new EcnUdpSocket(raw);
        using var sender = NativeDatagrams.Of(raw);
        sender.Send([1], socket.LocalEndPoint, 0x01);
        _ = await socket.ReceiveAsync(new byte[16], CancellationToken.None);
        Task<IceReceiveResult> waiting = socket
            .ReceiveAsync(new byte[16], CancellationToken.None)
            .AsTask();

        socket.Dispose();

        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => waiting);
    }

    [TestMethod]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task Receive_LargerThanTheBuffer_IsDropped()
    {
        using var raw = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        raw.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        using var socket = new EcnUdpSocket(raw);
        using var sender = new Socket(
            AddressFamily.InterNetwork,
            SocketType.Dgram,
            ProtocolType.Udp
        );
        _ = await sender.SendToAsync(new byte[9000], socket.LocalEndPoint);
        _ = await sender.SendToAsync(new byte[] { 7 }, socket.LocalEndPoint);

        IceReceiveResult result = await socket.ReceiveAsync(new byte[16], CancellationToken.None);

        Assert.AreEqual(1, result.Length);
    }

    private static async Task SendAndReadBackAsync(bool ipv6, byte codepoint)
    {
        IPAddress loopback = ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        if (ipv6 && !Socket.OSSupportsIPv6)
        {
            Assert.Inconclusive("IPv6 is not available on this host.");
        }

        using var rxRaw = new Socket(loopback.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        rxRaw.Bind(new IPEndPoint(loopback, 0));
        using var rx = new EcnUdpSocket(rxRaw);

        using var tx = new Socket(loopback.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        tx.Bind(new IPEndPoint(loopback, 0));

        byte[] payload = [0x10, 0x20, 0x30, 0x40];
        using var sender = NativeDatagrams.Of(tx);
        sender.Send(payload, rx.LocalEndPoint, codepoint);

        byte[] buffer = new byte[2048];
        IceReceiveResult result = await rx.ReceiveAsync(buffer, CancellationToken.None)
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System);

        Assert.AreEqual(payload.Length, result.Length);
        Assert.AreSequenceEqual(payload, buffer.AsSpan(0, result.Length).ToArray());
        // ! A bound socket has a local end point.
        Assert.AreEqual(
            ((IPEndPoint)tx.LocalEndPoint!).Port,
            result.RemoteEndPoint.Port,
            "source port from the parsed sockaddr"
        );
        Assert.AreEqual(
            codepoint,
            result.Ecn,
            $"expected ECN codepoint 0b{Convert.ToString(codepoint, 2).PadLeft(2, '0')} read back from the control message"
        );
    }
}
