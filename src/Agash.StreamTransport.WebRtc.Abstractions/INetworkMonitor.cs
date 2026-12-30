using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace Agash.StreamTransport.WebRtc;

/// <summary>
/// Observes the host's network interfaces and reports when they change - an interface added/removed, a link
/// going up/down, a Wi-Fi↔cellular transition. The default implementation rides the BCL's
/// <c>NetworkChange.NetworkAddressChanged</c> (netlink-backed on Linux), so it is cross-platform and
/// allocation-free in steady state - it only does work when a change actually fires, which is rare. The
/// mobility layer consumes this to pre-warm and fail over paths; on its own it is observability.
/// </summary>
[SuppressMessage(
    "Design",
    "CA1003",
    Justification = "The event hands over one value, and EventHandler<T> takes any type: a class around it would only be unwrapped again."
)]
public interface INetworkMonitor : IDisposable
{
    /// <summary>Raised when the set of operational interfaces changes, carrying the new snapshot.</summary>
    event EventHandler<ImmutableArray<NetworkPathInfo>>? NetworksChanged;

    /// <summary>Gets the current operational interfaces.</summary>
    ImmutableArray<NetworkPathInfo> Current { get; }

    /// <summary>Begin monitoring (idempotent). Populates <see cref="Current"/> and starts raising changes.</summary>
    void Start();
}
