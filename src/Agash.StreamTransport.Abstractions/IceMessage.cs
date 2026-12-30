using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>A trickled ICE candidate routed peer-to-peer through the router.</summary>
/// <param name="Candidate">The candidate line.</param>
/// <param name="SdpMid">The media stream identification, if any.</param>
/// <param name="SdpMLineIndex">The media line index, if any.</param>
/// <param name="From">Set by the router when forwarding; null when a client sends.</param>
/// <param name="To">Set by the client; the router routes by this field.</param>
public sealed record IceMessage(
    string Candidate,
    string? SdpMid,
    int? SdpMLineIndex,
    PeerId? From = null,
    PeerId? To = null
) : SignalingMessage;
