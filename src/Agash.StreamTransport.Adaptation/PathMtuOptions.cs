namespace Agash.StreamTransport.Adaptation;

/// <summary>The limits and timers of a <see cref="PathMtuDiscovery"/> (RFC 8899 section 5.1).</summary>
public sealed record PathMtuOptions
{
    /// <summary>
    /// Gets or initializes BASE_PLPMTU, also MIN_PLPMTU: the size packets start at and never go below. 1200 bytes of UDP
    /// payload, as RFC 8899 recommends and QUIC requires (RFC 9000 section 14.3).
    /// </summary>
    public int BaseSize { get; init; } = 1200;

    /// <summary>
    /// Gets or initializes MAX_PLPMTU, the largest size searched for: 1452 bytes, a 1500-byte Ethernet MTU less IPv6 and UDP
    /// headers, so a search stays within Ethernet on IPv4 and IPv6 alike.
    /// </summary>
    public int MaximumSize { get; init; } = 1452;

    /// <summary>Gets or initializes the search stops once the next size would differ from the last probed by less than this.</summary>
    public int MinimumChange { get; init; } = 20;

    /// <summary>Gets or initializes MAX_PROBES: how many times a size is probed before it counts as too large.</summary>
    public int MaximumProbes { get; init; } = 3;

    /// <summary>Gets or initializes PMTU_RAISE_TIMER: how long a complete search rests before looking for a larger size.</summary>
    public TimeSpan RaiseInterval { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Gets or initializes how long after a black hole, or a failed base probe, before searching again. Congestion can look like
    /// a black hole, so the search returns well before the raise interval.
    /// </summary>
    public TimeSpan BlackHoleCooldown { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Checks the options are consistent.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of range.</exception>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(BaseSize, 576);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaximumSize, BaseSize);
        ArgumentOutOfRangeException.ThrowIfLessThan(MinimumChange, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaximumProbes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(RaiseInterval, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(BlackHoleCooldown, TimeSpan.Zero);
    }
}
