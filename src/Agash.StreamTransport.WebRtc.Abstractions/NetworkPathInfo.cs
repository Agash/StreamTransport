using System.Collections.Immutable;
using System.Net;

namespace Agash.StreamTransport.WebRtc;

/// <summary>One operational network interface and the addresses it has.</summary>
/// <param name="Id">The interface id (stable across the process).</param>
/// <param name="Name">The interface name, for diagnostics.</param>
/// <param name="AdapterType">The classified link type.</param>
/// <param name="Addresses">The addresses a socket can be bound to, in no particular order.</param>
public readonly record struct NetworkPathInfo(
    string Id,
    string Name,
    NetworkAdapterType AdapterType,
    ImmutableArray<IPAddress> Addresses
)
{
    /// <summary>Whether both are the same interface with the same addresses, in any order.</summary>
    /// <param name="other">The other interface.</param>
    /// <returns>Whether nothing about it differs.</returns>
    public bool Equals(NetworkPathInfo other) =>
        string.Equals(Id, other.Id, StringComparison.Ordinal)
        && string.Equals(Name, other.Name, StringComparison.Ordinal)
        && AdapterType == other.AdapterType
        && Known(Addresses).ToHashSet().SetEquals(Known(other.Addresses));

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Id, Name, AdapterType);

    private static ImmutableArray<IPAddress> Known(ImmutableArray<IPAddress> addresses) =>
        addresses.IsDefault ? [] : addresses;
}
