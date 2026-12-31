using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace Agash.StreamTransport.WebRtc;

/// <summary>
/// Observes the host's network interfaces and reports when they change - an interface added/removed, a link
/// going up/down, an address gained or lost, a Wi-Fi↔cellular transition. The default implementation listens to
/// the system's announcements, so it does no work until something changes. The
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
