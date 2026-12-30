using System.Runtime.InteropServices;
using Agash.StreamTransport.Adaptation;

namespace Agash.StreamTransport.WebRtc;

/// <summary>A change of the circuit breaker that guards the path (RFC 8083).</summary>
/// <param name="State">The state it is in now.</param>
/// <param name="Reason">What brought it there.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct CircuitBreakerChange(
    CircuitBreakerState State,
    CircuitBreakerReason Reason
);
