using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>
/// Finds a local address in the user's list of what ICE gathers on. A selector is an interface's name, id or
/// description, a literal IP address, or the family keyword <c>ipv4</c>/<c>ipv6</c> (all case-insensitive).
/// </summary>
internal static class LocalAddressOrder
{
    /// <summary>The place of an address in the list: the first selector that matches it.</summary>
    /// <param name="selectors">The list; an empty one takes every address and prefers none.</param>
    /// <param name="nicName">The name of the address's interface.</param>
    /// <param name="nicId">The interface's id.</param>
    /// <param name="nicDescription">The interface's description.</param>
    /// <param name="address">The address.</param>
    /// <returns>The place, 0 for the first, or null for an address that is not to be used.</returns>
    public static int? RankOf(
        ImmutableArray<string> selectors,
        string nicName,
        string nicId,
        string nicDescription,
        IPAddress address
    )
    {
        for (int rank = 0; rank < selectors.Length; rank++)
        {
            string selector = selectors[rank];
            bool matches = selector.ToUpperInvariant() switch
            {
                "IPV4" => address.AddressFamily == AddressFamily.InterNetwork,
                "IPV6" => address.AddressFamily == AddressFamily.InterNetworkV6,
                _ => (IPAddress.TryParse(selector, out IPAddress? ip) && ip.Equals(address))
                    || nicName.Equals(selector, StringComparison.OrdinalIgnoreCase)
                    || nicId.Equals(selector, StringComparison.OrdinalIgnoreCase)
                    || nicDescription.Equals(selector, StringComparison.OrdinalIgnoreCase),
            };
            if (matches)
            {
                return rank;
            }
        }

        return selectors.IsEmpty ? 0 : null;
    }
}
