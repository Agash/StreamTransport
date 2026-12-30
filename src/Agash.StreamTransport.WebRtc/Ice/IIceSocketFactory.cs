using System.Collections.Immutable;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice.Sockets;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>Enumerates local addresses and binds <see cref="IIceSocket"/>s for ICE host-candidate gathering.</summary>
public interface IIceSocketFactory
{
    /// <summary>What the sockets it binds can do with the ECN field.</summary>
    EcnSupport Ecn => EcnSupport.None;

    /// <summary>The local addresses to gather host candidates on (loopback included only when asked).</summary>
    IEnumerable<IPAddress> GetLocalAddresses(bool includeLoopback);

    /// <summary>Bind a datagram socket to <paramref name="address"/> (ephemeral port). False if not bindable.</summary>
    bool TryBind(IPAddress address, out IIceSocket socket);
}
