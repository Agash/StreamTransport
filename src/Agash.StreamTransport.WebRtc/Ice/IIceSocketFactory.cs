using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>Enumerates local addresses and binds <see cref="IIceSocket"/>s for ICE host-candidate gathering.</summary>
public interface IIceSocketFactory
{
    /// <summary>Gets what the sockets it binds can do with the ECN field.</summary>
    EcnSupport Ecn => EcnSupport.None;

    /// <summary>The local addresses to gather host candidates on (loopback included only when asked).</summary>
    IEnumerable<IPAddress> GetLocalAddresses(bool includeLoopback);

    /// <summary>Whether this host still has an address, one it does not gather on included.</summary>
    bool IsAssigned(IPAddress address) =>
        GetLocalAddresses(includeLoopback: true).Contains(address);

    /// <summary>The place of an address in the order its interfaces are to be used in, 0 for the first.</summary>
    /// <param name="address">A local address.</param>
    /// <returns>The place; 0 for every address where there is no order.</returns>
    int RankOf(IPAddress address) => 0;

    /// <summary>Bind a datagram socket to <paramref name="address"/> (ephemeral port). False if not bindable.</summary>
    bool TryBind(IPAddress address, [NotNullWhen(true)] out IIceSocket? socket);
}
