namespace Agash.StreamTransport.WebRtc;

/// <summary>ICE candidate type (RFC 8445 §5.1.1), in increasing order of indirection.</summary>
public enum IceCandidateKind
{
    /// <summary>A candidate bound directly to a local interface address.</summary>
    Host = 0,

    /// <summary>A server-reflexive candidate: a public mapping discovered via STUN.</summary>
    ServerReflexive = 1,

    /// <summary>A peer-reflexive candidate: a mapping learned from an incoming connectivity check.</summary>
    PeerReflexive = 2,

    /// <summary>A relayed candidate allocated on a TURN server.</summary>
    Relayed = 3,
}
