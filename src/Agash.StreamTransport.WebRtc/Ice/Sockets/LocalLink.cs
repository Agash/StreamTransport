using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>One of this host's ways to a server: an interface, and the address the system sends from there.</summary>
/// <param name="Address">The address.</param>
/// <param name="Interface">The interface's name; null for a server on this host, where there is nothing to choose.</param>
/// <param name="Index">The interface's index.</param>
internal readonly record struct LocalLink(IPAddress Address, string? Interface, int Index)
{
    /// <summary>The link to a server on this host, which needs no interface.</summary>
    /// <param name="address">The address to send from.</param>
    /// <returns>The link.</returns>
    public static LocalLink OnThisHost(IPAddress address) => new(address, Interface: null, 0);

    /// <summary>
    /// Every link to a server, one per interface as libwebrtc gathers per network, the one the system would take first.
    /// </summary>
    /// <param name="server">The server.</param>
    /// <param name="allowed">The addresses that may be used. A server on this host needs none of them.</param>
    /// <param name="taken">Addresses the server is reached from already; their interfaces are left out.</param>
    /// <returns>The links; none when nothing allowed has a route to the server.</returns>
    public static IReadOnlyList<LocalLink> Toward(
        IPEndPoint server,
        IReadOnlySet<IPAddress> allowed,
        IReadOnlySet<IPAddress> taken
    )
    {
        IPAddress? preferred = SourceToward(server, nic: null);
        if (
            preferred is not null
            && (IPAddress.IsLoopback(preferred) || preferred.Equals(server.Address))
        )
        {
            return taken.Contains(preferred) ? [] : [OnThisHost(preferred)];
        }

        List<LocalLink> links = [];
        foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (
                nic.OperationalStatus != OperationalStatus.Up
                || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback
            )
            {
                continue;
            }

            IPInterfaceProperties properties = nic.GetIPProperties();
            IPAddress[] usable =
            [
                .. properties
                    .UnicastAddresses.Select(static a => a.Address)
                    .Where(a =>
                        a.AddressFamily == server.AddressFamily
                        && allowed.Contains(a)
                        && a.IsIPv6LinkLocal == server.Address.IsIPv6LinkLocal
                    ),
            ];
            if (usable.Length == 0 || usable.Any(taken.Contains))
            {
                continue;
            }

            (string Name, int Index) place = (nic.Name, IndexOf(properties, server.AddressFamily));
            if (SourceToward(server, place) is not { } source)
            {
                continue; // The interface has no route to the server.
            }

            // The system's choice, unless the user allowed only another address of the interface.
            LocalLink link = new(
                usable.Contains(source) ? source : usable[0],
                place.Name,
                place.Index
            );
            if (source.Equals(preferred))
            {
                links.Insert(0, link);
            }
            else
            {
                links.Add(link);
            }
        }

        return links;
    }

    /// <summary>The interface that has an address.</summary>
    /// <param name="address">The address.</param>
    /// <returns>Its name and index; null for none, as for the wildcard.</returns>
    public static (string Name, int Index)? InterfaceOf(IPAddress address)
    {
        foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            IPInterfaceProperties properties = nic.GetIPProperties();
            if (properties.UnicastAddresses.Any(a => a.Address.Equals(address)))
            {
                return (nic.Name, IndexOf(properties, address.AddressFamily));
            }
        }

        return null;
    }

    /// <summary>A TCP connection to a server over this link.</summary>
    /// <param name="server">The server.</param>
    /// <param name="cancellationToken">Cancels connecting.</param>
    /// <returns>The connected socket.</returns>
    /// <exception cref="SocketException">The server cannot be reached over the link.</exception>
    public async Task<Socket> ConnectTcpAsync(
        IPEndPoint server,
        CancellationToken cancellationToken
    )
    {
        var socket = new Socket(server.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };
        try
        {
            // Windows sends from the interface that has the address by itself.
            if (Interface is { } name && !OperatingSystem.IsWindows())
            {
                SendingInterface.Restrict(socket, name, Index);
            }

            socket.Bind(new IPEndPoint(Address, 0));
            await socket.ConnectAsync(server, cancellationToken).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static int IndexOf(IPInterfaceProperties properties, AddressFamily family) =>
        family == AddressFamily.InterNetworkV6
            ? properties.GetIPv6Properties().Index
            : properties.GetIPv4Properties().Index;

    // Connecting a datagram socket sends nothing: the system looks up the route and picks the source address by its own
    // rules (RFC 6724 section 5).
    [SuppressMessage(
        "Design",
        "MA0045",
        Justification = "Connecting a datagram socket does not wait."
    )]
    private static IPAddress? SourceToward(IPEndPoint server, (string Name, int Index)? nic)
    {
        using var route = new Socket(server.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            if (nic is { } place)
            {
                SendingInterface.Restrict(route, place.Name, place.Index);
            }

            route.Connect(server);
            return (route.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch (SocketException)
        {
            // Deliberately not logged: an interface without a route to the server is ordinary, and the caller says so
            // when none has one.
            return null;
        }
    }
}
