namespace Agash.StreamTransport.WebRtc;

/// <summary>The aggregate connection state of a <see cref="PeerConnection"/> (ICE + DTLS).</summary>
public enum PeerConnectionState
{
    /// <summary>Created, not yet negotiating.</summary>
    New,

    /// <summary>ICE and/or DTLS in progress.</summary>
    Connecting,

    /// <summary>ICE connected and DTLS-SRTP established; media can flow.</summary>
    Connected,

    /// <summary>Connectivity or the DTLS handshake failed.</summary>
    Failed,

    /// <summary>Closed.</summary>
    Closed,

    /// <summary>Established, but the selected path stopped receiving; connectivity may come back.</summary>
    Disconnected,
}
