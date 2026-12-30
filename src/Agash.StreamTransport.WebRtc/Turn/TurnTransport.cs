using System.Globalization;
using System.Net.Security;

namespace Agash.StreamTransport.WebRtc.Turn;

/// <summary>How a TURN client reaches its server (RFC 8656 section 3.1).</summary>
public enum TurnTransport
{
    /// <summary>UDP, the default and the lowest overhead.</summary>
    Udp,

    /// <summary>TCP, for networks that block UDP.</summary>
    Tcp,

    /// <summary>TLS over TCP (<c>turns:</c>), for networks that admit only HTTPS-like traffic.</summary>
    Tls,
}
