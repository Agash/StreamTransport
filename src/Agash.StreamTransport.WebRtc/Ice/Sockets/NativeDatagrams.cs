using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;

namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>
/// Datagrams with their traffic class (DSCP and ECN) on one UDP socket, through the system's own calls. The
/// managed <see cref="Socket"/> drops the control message the class arrives in
/// (<see cref="IPPacketInformation"/> carries only the destination address and interface) and cannot attach one
/// to a datagram it sends. Marking each datagram on its own lets media carry ECT while STUN, DTLS and RTCP on
/// the same socket do not (RFC 6679 section 7.3.1).
/// </summary>
internal abstract class NativeDatagrams : IDisposable
{
    /// <summary>IPPROTO_IP.</summary>
    protected const int IpLevel = 0;

    /// <summary>IPPROTO_IPV6.</summary>
    protected const int Ipv6Level = 41;

    // IPV6_DONTFRAG: ws2ipdef.h on Windows, netinet/in.h on Linux and macOS.
    private static readonly int _ipv6DontFragment = OperatingSystem.IsWindows() ? 14 : 62;

    private readonly DestinationCache _destinations = new();

    private protected NativeDatagrams(Socket socket)
    {
        Socket = socket;
        Ipv6 = socket.AddressFamily == AddressFamily.InterNetworkV6;
        Senders = new SenderCache(Ipv6);
    }

    /// <summary>Gets a value indicating whether the system has the calls: Linux, macOS, and Windows from build 20348.</summary>
    public static bool IsSupported { get; } =
        !OperatingSystem.IsWindows() || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348);

    /// <summary>Gets the socket, in blocking mode.</summary>
    protected Socket Socket { get; }

    /// <summary>Gets a value indicating whether it is an IPv6 socket.</summary>
    protected bool Ipv6 { get; }

    /// <summary>Gets the endpoints datagrams came from.</summary>
    protected SenderCache Senders { get; }

    /// <summary>The native datagrams of a socket, which is asked to report received traffic classes.</summary>
    /// <param name="socket">A bound UDP socket.</param>
    /// <returns>Its datagrams.</returns>
    public static NativeDatagrams Of(Socket socket)
    {
        NativeDatagrams datagrams;
        if (OperatingSystem.IsWindows())
        {
            datagrams = new WindowsDatagrams(socket);
        }
        else
        {
            datagrams = OperatingSystem.IsMacOS()
                ? new UnixDatagrams(socket, UnixTrafficClass.MacOS)
                : new UnixDatagrams(socket, UnixTrafficClass.Linux);
        }

        try
        {
            datagrams.ReportTrafficClass();
        }
        catch (SocketException)
        {
            // Deliberately not logged: a stack without the option delivers no ECN marks, which the receive
            // path already reads as not ECN-capable; it would log once for every socket.
        }

        return datagrams;
    }

    /// <summary>
    /// Stops this host fragmenting a socket's IPv6 datagrams (RFC 3542 section 11.2), which
    /// <see cref="Socket.DontFragment"/> does not set for IPv6 on every system.
    /// </summary>
    /// <param name="socket">An IPv6 UDP socket.</param>
    public static void ForbidIpv6Fragmentation(Socket socket) =>
        SetOption(socket, Ipv6Level, _ipv6DontFragment, 1);

    /// <summary>
    /// Makes a socket's datagrams leave through one interface, whichever has the better default route. Linux picks the
    /// interface by the destination alone, so with two modems everything would go through one of them; Windows picks one
    /// that has the socket's address by itself.
    /// </summary>
    /// <remarks>
    /// <para>
    /// IPv4: <c>IP_UNICAST_IF</c>, which only says where datagrams leave. IPv6 has the option too, but a socket with a
    /// source address gets no more than a preference from it: between default routes of different metrics the better one
    /// still wins (<c>ip6_route_output_flags</c> asks for the interface strictly only without a source address, or for a
    /// socket bound to a device). So IPv6 takes <c>SO_BINDTODEVICE</c>, which any user may set since Linux 5.7.
    /// </para>
    /// <para>
    /// A socket bound to a device still hears a peer on this machine that sends to its address: IPv6 counts such a
    /// datagram as arriving at the interface that has the address.
    /// </para>
    /// </remarks>
    /// <param name="socket">A UDP socket, bound to one of the interface's addresses.</param>
    /// <param name="name">The interface's name.</param>
    /// <param name="index">Its index.</param>
    [SupportedOSPlatform("linux")]
    public static void SendThrough(Socket socket, string name, int index)
    {
        if (socket.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // asm-generic/socket.h: SOL_SOCKET, SO_BINDTODEVICE, with a terminated name.
            socket.SetRawSocketOption(1, 25, Encoding.UTF8.GetBytes(name + '\0'));
        }
        else
        {
            // linux/in.h; the index is in network byte order.
            SetOption(socket, IpLevel, 50, IPAddress.HostToNetworkOrder(index));
        }
    }

    /// <summary>Sends one datagram.</summary>
    /// <param name="payload">The datagram.</param>
    /// <param name="destination">Where it goes.</param>
    /// <param name="trafficClass">
    /// The DSCP in the upper six bits, the ECN codepoint in the lower two.
    /// </param>
    /// <exception cref="SocketException">The send failed.</exception>
    public void Send(ReadOnlySpan<byte> payload, IPEndPoint destination, byte trafficClass)
    {
        if (trafficClass == 0)
        {
            SendUnmarked(payload, destination);
        }
        else
        {
            SendMarked(payload, destination, trafficClass);
        }
    }

    /// <summary>
    /// Ends the receive in progress and any later one; the socket itself is its owner's to close, after this.
    /// </summary>
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Waits for one datagram. One thread receives.</summary>
    /// <param name="buffer">Where it goes; a larger datagram is dropped.</param>
    /// <param name="datagram">Its length, traffic class and sender.</param>
    /// <returns>False on an error, or when the receive was ended.</returns>
    /// <exception cref="ObjectDisposedException">The datagrams or the socket are closed.</exception>
    public abstract bool TryReceive(Span<byte> buffer, out ReceivedDatagram datagram);

    /// <summary>Sets a socket option by its native number, which the managed names do not cover.</summary>
    /// <param name="socket">The socket.</param>
    /// <param name="level">The protocol level.</param>
    /// <param name="option">The option.</param>
    /// <param name="value">Its value.</param>
    protected static void SetOption(Socket socket, int level, int option, int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        socket.SetRawSocketOption(level, option, bytes);
    }

    /// <summary>Sends one datagram without a traffic class.</summary>
    /// <param name="payload">The datagram.</param>
    /// <param name="destination">Where it goes.</param>
    /// <exception cref="SocketException">The send failed.</exception>
    protected void SendUnmarked(ReadOnlySpan<byte> payload, IPEndPoint destination) =>
        _ = Socket.SendTo(payload, SocketFlags.None, _destinations.Of(destination));

    /// <summary>Ends the receive in progress, where closing the socket does not.</summary>
    /// <param name="disposing">Whether it is disposed, rather than finalized.</param>
    protected virtual void Dispose(bool disposing) { }

    /// <summary>Asks the system to deliver each datagram's traffic class.</summary>
    protected abstract void ReportTrafficClass();

    /// <summary>Sends a datagram with a control message that sets its traffic class.</summary>
    /// <param name="payload">The datagram.</param>
    /// <param name="destination">Where it goes.</param>
    /// <param name="trafficClass">The traffic class.</param>
    protected abstract void SendMarked(
        ReadOnlySpan<byte> payload,
        IPEndPoint destination,
        byte trafficClass
    );
}
