namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>How a Unix system carries the traffic class.</summary>
/// <param name="Layout">The layout of its control messages.</param>
/// <param name="Ipv4">The numbers of an IPv4 socket.</param>
/// <param name="Ipv6">The numbers of an IPv6 socket.</param>
internal sealed record UnixTrafficClass(
    ControlMessageLayout Layout,
    UnixTrafficClassNumbers Ipv4,
    UnixTrafficClassNumbers Ipv6
)
{
    /// <summary>Gets linux/in.h and linux/in6.h.</summary>
    public static UnixTrafficClass Linux { get; } =
        new(ControlMessageLayout.EightByte, new(0, 1, 13), new(41, 67, 66));

    /// <summary>Gets netinet/in.h and netinet6/in6.h, whose IPV6_RECVTCLASS is not FreeBSD's.</summary>
    public static UnixTrafficClass MacOS { get; } =
        new(ControlMessageLayout.FourByte, new(0, 3, 27), new(41, 36, 35));
}
