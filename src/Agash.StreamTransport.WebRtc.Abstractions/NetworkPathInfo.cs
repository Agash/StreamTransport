using System.Collections.Immutable;

namespace Agash.StreamTransport.WebRtc;

/// <summary>A snapshot of one operational network interface (the bits mobility cares about).</summary>
/// <param name="Id">The interface id (stable across the process).</param>
/// <param name="Name">The interface name, for diagnostics.</param>
/// <param name="AdapterType">The classified link type.</param>
/// <param name="IsUp">Whether the interface is operational.</param>
public readonly record struct NetworkPathInfo(
    string Id,
    string Name,
    NetworkAdapterType AdapterType,
    bool IsUp
);
