namespace Agash.StreamTransport.WebRtc;

/// <summary>
/// The DTLS role chosen by the <c>a=setup</c> SDP attribute (RFC 4145 / RFC 8842). <c>actpass</c> in an
/// offer collapses to <see cref="Server"/> or <see cref="Client"/> once the answer picks a side.
/// </summary>
public enum DtlsRole
{
    /// <summary>DTLS client - sends <c>ClientHello</c> and initiates the handshake (<c>a=setup:active</c>).</summary>
    Client = 0,

    /// <summary>DTLS server - listens for <c>ClientHello</c> (<c>a=setup:passive</c>).</summary>
    Server = 1,
}
