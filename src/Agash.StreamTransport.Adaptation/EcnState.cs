namespace Agash.StreamTransport.Adaptation;

/// <summary>Where a path's ECN support stands.</summary>
public enum EcnState
{
    /// <summary>ECN was not agreed with the peer: nothing is marked.</summary>
    Disabled,

    /// <summary>A fraction of packets is marked until feedback shows the marks arrive intact.</summary>
    Testing,

    /// <summary>The path carries the marks: every media packet is marked.</summary>
    Capable,

    /// <summary>
    /// The path loses, clears or rewrites marked packets: nothing is marked until a later retry.
    /// </summary>
    Failed,
}
