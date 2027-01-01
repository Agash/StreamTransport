using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Agash.StreamTransport.WebRtc.Ice.Sockets;

namespace Agash.StreamTransport.WebRtc.Tests;

[TestClass]
[OSCondition(OperatingSystems.Linux | OperatingSystems.OSX)]
public sealed class SendingInterfaceTests(TestContext context)
{
    [TestMethod]
    public void Keep_Ipv6_BindsTheSocketToTheInterface()
    {
        (NetworkInterface nic, IPAddress address) = Usable(AddressFamily.InterNetworkV6);
        using Socket socket = Bound(address);

        SendingInterface.Keep(socket, nic.Name, nic.GetIPProperties().GetIPv6Properties().Index);

        Span<byte> value = stackalloc byte[16];
        if (OperatingSystem.IsMacOS())
        {
            _ = socket.GetRawSocketOption(41, 125, value);
            Assert.AreEqual(
                nic.GetIPProperties().GetIPv6Properties().Index,
                BitConverter.ToInt32(value)
            );
        }
        else
        {
            int length = socket.GetRawSocketOption(1, 25, value);
            Assert.AreEqual(nic.Name, Encoding.UTF8.GetString(value[..length]).TrimEnd('\0'));
        }
    }

    [TestMethod]
    [DataRow(AddressFamily.InterNetwork)]
    [DataRow(AddressFamily.InterNetworkV6)]
    public void Keep_BothEndsOnThisMachine_StillHearEachOther(AddressFamily family)
    {
        (NetworkInterface nic, IPAddress address) = Usable(family);
        IPInterfaceProperties properties = nic.GetIPProperties();
        int index =
            family == AddressFamily.InterNetworkV6
                ? properties.GetIPv6Properties().Index
                : properties.GetIPv4Properties().Index;
        using Socket sender = Bound(address);
        using Socket receiver = Bound(address);
        SendingInterface.Keep(sender, nic.Name, index);
        SendingInterface.Keep(receiver, nic.Name, index);
        receiver.ReceiveTimeout = 5000;

        _ = sender.SendTo([1, 2, 3], new IPEndPoint(address, Port(receiver)));

        Assert.AreEqual(3, receiver.Receive(new byte[8]));
    }

    private static int Port(Socket socket) => ((IPEndPoint?)socket.LocalEndPoint)?.Port ?? 0;

    private static Socket Bound(IPAddress address)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(address, 0));
        return socket;
    }

    // An address a peer could reach; without one, as in a container with no network, there is nothing to test.
    private (NetworkInterface Nic, IPAddress Address) Usable(AddressFamily family)
    {
        foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (
                nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
                && nic.OperationalStatus == OperationalStatus.Up
                && nic.GetIPProperties()
                    .UnicastAddresses.Select(a => a.Address)
                    .FirstOrDefault(a => a.AddressFamily == family && !a.IsIPv6LinkLocal)
                    is { } address
            )
            {
                context.WriteLine($"{nic.Name} {family}");
                return (nic, address);
            }
        }

        Assert.Inconclusive($"No interface with a {family} address.");
        return default;
    }
}
