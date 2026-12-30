namespace Agash.StreamTransport;

/// <summary>An SDP session description exchanged during the WebRTC handshake.</summary>
/// <param name="Kind">Offer or answer.</param>
/// <param name="Sdp">The SDP payload.</param>
public readonly record struct SessionDescription(SdpKind Kind, string Sdp);
