using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice.Sockets;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>The production <see cref="IIceSocketFactory"/>: real UDP sockets over the host's interfaces.</summary>
/// <param name="localAddressPreferences">
/// The local addresses to gather on, the preferred first, as <see cref="LocalAddressOrder"/> reads them; empty for all of them.
/// </param>
internal sealed class UdpIceSocketFactory(ImmutableArray<string> localAddressPreferences)
    : IIceSocketFactory
{
    private readonly ImmutableArray<string> _preferences = localAddressPreferences;

    /// <summary>Initializes a new instance of the <see cref="UdpIceSocketFactory"/> class: gather on every usable local address.</summary>
    public UdpIceSocketFactory()
        : this([]) { }

    /// <inheritdoc/>
    public EcnSupport Ecn => NativeDatagrams.IsSupported ? EcnSupport.SetRead : EcnSupport.None;

    /// <inheritdoc/>
    public IEnumerable<IPAddress> GetLocalAddresses(bool includeLoopback) =>
        GetLocalAddresses(includeLoopback, _preferences).Select(static local => local.Address);

    /// <inheritdoc/>
    public bool IsAssigned(IPAddress address) =>
        GetLocalAddresses(includeLoopback: true, preferences: [])
            .Any(local => local.Address.Equals(address));

    /// <inheritdoc/>
    public int RankOf(IPAddress address) =>
        _preferences.IsEmpty
            ? 0
            : GetLocalAddresses(includeLoopback: true, _preferences)
                .FirstOrDefault(local => local.Address.Equals(address))
                .Rank;

    /// <inheritdoc/>
    public bool TryBind(IPAddress address, [NotNullWhen(true)] out IIceSocket? socket)
    {
        try
        {
            socket = Bind(address);
            return true;
        }
        catch (SocketException)
        {
            socket = null;
            return false; // family unavailable / address not bindable.
        }
    }

    /// <summary>A UDP socket on an address, at a port the system picks.</summary>
    /// <param name="address">The local address.</param>
    /// <returns>The socket.</returns>
    /// <exception cref="SocketException">The address cannot be bound.</exception>
    internal static IIceSocket Bind(IPAddress address)
    {
        var raw = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            raw.Bind(new IPEndPoint(address, 0));
            if (OperatingSystem.IsLinux() && InterfaceOf(address) is { } nic)
            {
                NativeDatagrams.SendThrough(raw, nic.Name, nic.Index);
            }

            ForbidFragmentation(raw);
            // The native socket reads and sets the ECN field per datagram (recvmsg/sendmsg on POSIX, WSARecvMsg
            // and WSASendMsg on Windows 10 build 20348 and later); older Windows gets the managed socket.
            return NativeDatagrams.IsSupported ? new EcnUdpSocket(raw) : new UdpIceSocket(raw);
        }
        catch
        {
            raw.Dispose();
            throw;
        }
    }

    // RFC 8899 section 3: datagrams leave with the Don't Fragment bit (IPv4) and are never fragmented by this
    // host (IPv6), so a path MTU probe larger than the path is lost rather than fragmented, delivered and
    // taken as proof of a larger MTU. Linux sets it on UDP by default; Windows and macOS do not. An
    // oversize send then fails with EMSGSIZE, which the sender treats as a lost packet.
    internal static bool ForbidFragmentation(Socket socket)
    {
        try
        {
            if (socket.AddressFamily == AddressFamily.InterNetworkV6)
            {
                NativeDatagrams.ForbidIpv6Fragmentation(socket);
            }
            else
            {
                socket.DontFragment = true;
            }

            return true;
        }
        catch (Exception exception) when (exception is SocketException or NotSupportedException)
        {
            // Deliberately not logged: a stack without the option fragments as before, which path MTU
            // discovery then cannot see; it would log once for every socket on such a system.
            return false;
        }
    }

    // The interface that has the address; null for none, as for the wildcard.
    private static (string Name, int Index)? InterfaceOf(IPAddress address)
    {
        foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            IPInterfaceProperties properties = nic.GetIPProperties();
            if (properties.UnicastAddresses.Any(a => a.Address.Equals(address)))
            {
                int index =
                    address.AddressFamily == AddressFamily.InterNetworkV6
                        ? properties.GetIPv6Properties().Index
                        : properties.GetIPv4Properties().Index;
                return (nic.Name, index);
            }
        }

        return null;
    }

    private static IEnumerable<(IPAddress Address, int Rank)> GetLocalAddresses(
        bool includeLoopback,
        ImmutableArray<string> preferences
    )
    {
        var seen = new HashSet<IPAddress>();
        foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback && !includeLoopback)
            {
                continue;
            }

            foreach (UnicastIPAddressInformation info in nic.GetIPProperties().UnicastAddresses)
            {
                IPAddress a = info.Address;
                if (
                    a.AddressFamily
                    is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                )
                {
                    continue;
                }

                if (
                    LocalAddressOrder.RankOf(preferences, nic.Name, nic.Id, nic.Description, a)
                        is { } rank
                    && seen.Add(a)
                )
                {
                    yield return (a, rank);
                }
            }
        }
    }

    private sealed class UdpIceSocket : IIceSocket
    {
        private readonly Socket _socket;
        private readonly EndPoint _receiveFrom;

        public UdpIceSocket(Socket socket)
        {
            _socket = socket;
            // ! A bound socket has a local end point.
            LocalEndPoint = (IPEndPoint)socket.LocalEndPoint!;
            _receiveFrom = new IPEndPoint(
                LocalEndPoint.AddressFamily == AddressFamily.InterNetworkV6
                    ? IPAddress.IPv6Any
                    : IPAddress.Any,
                0
            );
        }

        public IPEndPoint LocalEndPoint { get; }

        public async ValueTask SendAsync(
            ReadOnlyMemory<byte> data,
            IPEndPoint destination,
            IpMarking marking,
            CancellationToken cancellationToken = default
        ) =>
            await _socket
                .SendToAsync(data, SocketFlags.None, destination, cancellationToken)
                .ConfigureAwait(false);

        // The managed Socket API does not surface the received ECN field (ReceiveMessageFrom exposes only
        // IPPacketInformation, never the control messages that carry it), so this socket reports Not-ECT and
        // the session runs without ECN (RFC 6679 section 7.2's fallback).
        public async ValueTask<IceReceiveResult> ReceiveAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken
        )
        {
            SocketReceiveFromResult result = await _socket
                .ReceiveFromAsync(buffer, SocketFlags.None, _receiveFrom, cancellationToken)
                .ConfigureAwait(false);
            return new IceReceiveResult(result.ReceivedBytes, (IPEndPoint)result.RemoteEndPoint);
        }

        public void Dispose() => _socket.Dispose();
    }
}
