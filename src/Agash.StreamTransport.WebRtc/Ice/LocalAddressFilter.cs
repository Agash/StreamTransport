using System.Collections.Immutable;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice.Sockets;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>
/// Matches a local address against the user's ICE gathering preferences. A selector is a NIC name/id/description,
/// a literal IP address, or the family keyword <c>ipv4</c>/<c>ipv6</c> (all case-insensitive). An address is
/// included if the preference list is empty (no restriction) or it matches at least one selector.
/// </summary>
public static class LocalAddressFilter
{
    /// <summary>True if <paramref name="address"/> on the given NIC should be gathered under <paramref name="selectors"/>
    /// (empty selectors include everything; otherwise a match on family keyword, literal IP, or NIC name/id/description).</summary>
    public static bool Includes(
        ImmutableArray<string> selectors,
        string nicName,
        string nicId,
        string nicDescription,
        IPAddress address
    )
    {
        if (selectors.Length == 0)
        {
            return true;
        }

        foreach (string selector in selectors)
        {
            if (selector.Equals("ipv4", StringComparison.OrdinalIgnoreCase))
            {
                if (address.AddressFamily == AddressFamily.InterNetwork)
                {
                    return true;
                }

                continue;
            }

            if (selector.Equals("ipv6", StringComparison.OrdinalIgnoreCase))
            {
                if (address.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    return true;
                }

                continue;
            }

            if (IPAddress.TryParse(selector, out IPAddress? ip) && ip.Equals(address))
            {
                return true;
            }

            if (
                nicName.Equals(selector, StringComparison.OrdinalIgnoreCase)
                || nicId.Equals(selector, StringComparison.OrdinalIgnoreCase)
                || nicDescription.Equals(selector, StringComparison.OrdinalIgnoreCase)
            )
            {
                return true;
            }
        }

        return false;
    }
}
