using System.Buffers.Binary;
using System.Net;

namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>
/// A native sockaddr_in or sockaddr_in6: port at 2, then the IPv4 address at 4, or the IPv6 flow at 4, address
/// at 8 and scope at 24. The family before the port is two bytes on Linux and Windows, and a length byte
/// and a family byte on macOS.
/// </summary>
internal static class NativeSocketAddress
{
    /// <summary>The bytes of the larger kind.</summary>
    public const int MaximumLength = Ipv6Length;

    private const int Ipv4Length = 16;
    private const int Ipv6Length = 28;

    private const byte Ipv4Family = 2;

    private static readonly byte _ipv6Family = Ipv6Family();

    /// <summary>The bytes an address takes.</summary>
    /// <param name="ipv6">Whether it is an IPv6 one.</param>
    /// <returns>The length.</returns>
    public static int LengthOf(bool ipv6) => ipv6 ? Ipv6Length : Ipv4Length;

    /// <summary>Writes an endpoint, an IPv4 one as an IPv4-mapped address for an IPv6 socket.</summary>
    /// <param name="into">Where it goes: <see cref="MaximumLength"/> bytes.</param>
    /// <param name="endpoint">The endpoint.</param>
    /// <param name="ipv6">Whether the socket is an IPv6 one.</param>
    /// <returns>The bytes written.</returns>
    public static int Write(Span<byte> into, IPEndPoint endpoint, bool ipv6)
    {
        int length = LengthOf(ipv6);
        into[..length].Clear();
        byte family = ipv6 ? _ipv6Family : Ipv4Family;
        (into[0], into[1]) = OperatingSystem.IsMacOS() ? ((byte)length, family) : (family, (byte)0);
        BinaryPrimitives.WriteUInt16BigEndian(into[2..], (ushort)endpoint.Port);
        if (ipv6)
        {
            IPAddress address = endpoint.Address.MapToIPv6();
            _ = address.TryWriteBytes(into[8..], out _);
            BinaryPrimitives.WriteUInt32LittleEndian(into[24..], (uint)address.ScopeId);
        }
        else
        {
            _ = endpoint.Address.TryWriteBytes(into[4..], out _);
        }

        return length;
    }

    /// <summary>Reads an address. Its layout follows the socket's family, so its family bytes are not read.</summary>
    /// <param name="address">The native address.</param>
    /// <param name="ipv6">Whether the socket is an IPv6 one.</param>
    /// <returns>The endpoint.</returns>
    public static IPEndPoint Read(ReadOnlySpan<byte> address, bool ipv6)
    {
        int port = BinaryPrimitives.ReadUInt16BigEndian(address[2..]);

        // The scope names the interface of a link-local address, which a reply needs.
        IPAddress ip = ipv6
            ? new IPAddress(
                address.Slice(8, 16),
                BinaryPrimitives.ReadUInt32LittleEndian(address[24..])
            )
            : new IPAddress(address.Slice(4, 4));
        return new IPEndPoint(ip, port);
    }

    // AF_INET6 is a number of its own on every system.
    private static byte Ipv6Family()
    {
        if (OperatingSystem.IsMacOS())
        {
            return 30;
        }

        return OperatingSystem.IsWindows() ? (byte)23 : (byte)10;
    }
}
