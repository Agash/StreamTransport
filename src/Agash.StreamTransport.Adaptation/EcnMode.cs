namespace Agash.StreamTransport.Adaptation;

/// <summary>How the path signals congestion with ECN, which decides the response to a CE mark.</summary>
public enum EcnMode
{
    /// <summary>The path does not carry ECN; congestion shows as loss and delay only.</summary>
    None,

    /// <summary>Classic ECN (RFC 3168): a CE mark backs off by a fixed factor, like a loss but less.</summary>
    Classic,

    /// <summary>L4S (RFC 9331): the window shrinks in proportion to the fraction of packets marked.</summary>
    L4s,
}
