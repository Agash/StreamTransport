using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>
/// An ICE server a peer should use, shaped to mirror the W3C <c>RTCIceServer</c> dictionary so browser
/// clients can pass it straight into <c>new RTCPeerConnection({ iceServers })</c>. STUN entries omit the
/// credentials; TURN entries carry the ephemeral username/credential pair.
/// </summary>
/// <param name="Urls">One or more ICE URLs (e.g. <c>stun:host:3478</c>, <c>turn:host:3478?transport=udp</c>).</param>
/// <param name="Username">TURN username, or null for STUN.</param>
/// <param name="Credential">TURN credential, or null for STUN.</param>
public sealed record IceServer(
    ImmutableArray<string> Urls,
    string? Username = null,
    string? Credential = null
);
