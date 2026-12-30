using System.Collections.Immutable;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice.Sockets;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>What a socket can do with the ECN field (RFC 6679 section 6.1's <c>mode</c>).</summary>
public enum EcnSupport
{
    /// <summary>Neither set nor read.</summary>
    None,

    /// <summary>Can mark sent datagrams but not read received marks.</summary>
    SetOnly,

    /// <summary>Can read received marks but not mark sent datagrams.</summary>
    ReadOnly,

    /// <summary>Both.</summary>
    SetRead,
}
