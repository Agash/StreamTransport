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

    /// <summary>Bind a datagram socket to <paramref name="address"/> (ephemeral port). False if not bindable.</summary>
    bool TryBind(IPAddress address, [NotNullWhen(true)] out IIceSocket? socket);
}
