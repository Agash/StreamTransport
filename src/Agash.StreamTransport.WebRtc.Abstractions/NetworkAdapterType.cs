using System.Collections.Immutable;

namespace Agash.StreamTransport.WebRtc;

/// <summary>The kind of physical link a network interface represents, as far as we can classify it.</summary>
public enum NetworkAdapterType
{
    /// <summary>Unclassified.</summary>
    Unknown,

    /// <summary>Wired Ethernet.</summary>
    Ethernet,

    /// <summary>Wi-Fi (802.11).</summary>
    Wifi,

    /// <summary>Mobile broadband / cellular (WWAN).</summary>
    Cellular,

    /// <summary>Loopback.</summary>
    Loopback,

    /// <summary>Some other interface (tunnel, virtual, ...).</summary>
    Other,
}
