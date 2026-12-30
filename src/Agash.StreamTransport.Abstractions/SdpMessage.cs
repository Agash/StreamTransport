using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>
/// An SDP offer or answer routed peer-to-peer through the router. The sender sets <see cref="To"/>; the
/// router stamps <see cref="From"/> from the originating connection so it cannot be spoofed.
/// </summary>
/// <param name="Kind">Offer or answer.</param>
/// <param name="Sdp">The SDP payload.</param>
/// <param name="From">Set by the router when forwarding; null when a client sends.</param>
/// <param name="To">Set by the client; the router routes by this field.</param>
public sealed record SdpMessage(SdpKind Kind, string Sdp, PeerId? From = null, PeerId? To = null)
    : SignalingMessage;
