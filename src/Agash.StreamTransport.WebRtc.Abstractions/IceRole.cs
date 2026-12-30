namespace Agash.StreamTransport.WebRtc;

/// <summary>
/// The ICE role of an agent (RFC 8445 §6.1). The controlling agent nominates the candidate pair used
/// for media; the controlled agent follows. The offerer is controlling in a full ICE exchange.
/// </summary>
public enum IceRole
{
    /// <summary>Controlled agent - follows the controlling agent's nomination.</summary>
    Controlled = 0,

    /// <summary>Controlling agent - nominates the selected candidate pair.</summary>
    Controlling = 1,
}
