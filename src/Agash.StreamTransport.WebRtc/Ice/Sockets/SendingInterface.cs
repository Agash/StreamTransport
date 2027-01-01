using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>Makes a socket's packets leave through one interface, whichever has the better default route.</summary>
internal static class SendingInterface
{
    private const int IpLevel = 0;
    private const int Ipv6Level = 41;

    /// <summary>
    /// Whether the system has to be told the interface of a datagram socket that is bound to one of its addresses.
    /// Linux picks the interface by the destination alone, so with two modems everything would go through one of them.
    /// macOS follows the source address for IPv4; an IPv6 datagram from a second link's address it loses without an
    /// error. Windows follows the source address for both.
    /// </summary>
    /// <param name="family">The socket's address family.</param>
    /// <returns>Whether <see cref="Keep"/> is needed.</returns>
    public static bool IsNeededFor(AddressFamily family) =>
        OperatingSystem.IsLinux()
        || (OperatingSystem.IsMacOS() && family == AddressFamily.InterNetworkV6);

    /// <summary>
    /// Keeps a datagram socket that is bound to an interface's address on that interface. It still hears a peer on this
    /// machine that sends to its address.
    /// </summary>
    /// <remarks>
    /// Linux, IPv4: <c>IP_UNICAST_IF</c>, which only says where datagrams leave; a socket bound to the device would not
    /// hear this machine, whose own datagrams arrive on the loopback. IPv6 has the option too, but a socket with a source
    /// address gets no more than a preference from it: between default routes of different metrics the better one still
    /// wins (<c>ip6_route_output_flags</c> asks for the interface strictly only without a source address, or for a socket
    /// bound to a device). So IPv6 is bound to the device, where such a datagram counts as arriving at the interface that
    /// has the address.
    /// </remarks>
    /// <param name="socket">A UDP socket, bound to one of the interface's addresses.</param>
    /// <param name="name">The interface's name.</param>
    /// <param name="index">Its index.</param>
    public static void Keep(Socket socket, string name, int index)
    {
        if (OperatingSystem.IsLinux() && socket.AddressFamily == AddressFamily.InterNetwork)
        {
            // linux/in.h; the index is in network byte order.
            SetOption(socket, IpLevel, 50, IPAddress.HostToNetworkOrder(index));
        }
        else
        {
            Restrict(socket, name, index);
        }
    }

    /// <summary>
    /// Restricts a socket to an interface before it connects: the route and the source address are then chosen among the
    /// interface's own.
    /// </summary>
    /// <param name="socket">The socket.</param>
    /// <param name="name">The interface's name.</param>
    /// <param name="index">Its index.</param>
    public static void Restrict(Socket socket, string name, int index)
    {
        bool ipv6 = socket.AddressFamily == AddressFamily.InterNetworkV6;
        if (OperatingSystem.IsLinux())
        {
            // asm-generic/socket.h: SOL_SOCKET, SO_BINDTODEVICE, with a terminated name. Any user may set it since
            // Linux 5.7.
            socket.SetRawSocketOption(1, 25, Encoding.UTF8.GetBytes(name + '\0'));
        }
        else if (OperatingSystem.IsMacOS())
        {
            // netinet/in.h IP_BOUND_IF and netinet6/in6.h IPV6_BOUND_IF.
            SetOption(socket, ipv6 ? Ipv6Level : IpLevel, ipv6 ? 125 : 25, index);
        }
        else
        {
            // ws2ipdef.h IP_UNICAST_IF, in network byte order, and IPV6_UNICAST_IF, in the host's.
            SetOption(
                socket,
                ipv6 ? Ipv6Level : IpLevel,
                31,
                ipv6 ? index : IPAddress.HostToNetworkOrder(index)
            );
        }
    }

    private static void SetOption(Socket socket, int level, int option, int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        _ = BitConverter.TryWriteBytes(bytes, value);
        socket.SetRawSocketOption(level, option, bytes);
    }
}
