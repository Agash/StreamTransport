namespace Agash.StreamTransport.Adaptation;

/// <summary>Where a <see cref="PathMtuDiscovery"/> stands (RFC 8899 section 5.2).</summary>
public enum PathMtuState
{
    /// <summary>Confirming the path carries the base size, with a probe of that size.</summary>
    Base,

    /// <summary>Probing for a larger size than the one confirmed.</summary>
    Searching,

    /// <summary>The search is done; it starts again after the raise interval, or after a black hole's cooldown.</summary>
    SearchComplete,

    /// <summary>
    /// The path did not carry a probe of the base size. Packets stay at the base size, the smallest this
    /// transport uses, and the base probe is tried again after the black hole cooldown.
    /// </summary>
    Error,
}
