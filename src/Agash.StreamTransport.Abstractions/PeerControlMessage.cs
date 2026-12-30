using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>
/// A generic application-level message routed between peers through the signaling link, alongside SDP/ICE.
/// The transport itself never interprets <see cref="Topic"/> or <see cref="Payload"/> - they are an opaque
/// contract between the peers - so this is the reusable host-to-host channel: a host application can carry
/// its own inter-client messages over the same relay/SignalR connection, and the media layer uses it for
/// pre-offer negotiation (e.g. <c>stream.alpha</c>). Delivery is ordered relative to SDP/ICE on the same
/// link, so a control message sent before an offer is observed before that offer on the far side.
/// </summary>
/// <param name="Topic">A namespaced message kind the peers agree on (e.g. <c>"stream.alpha"</c>).</param>
/// <param name="Payload">An opaque, caller-encoded payload (a scalar, or JSON for structured data).</param>
/// <param name="From">Set by the router when forwarding; null when a client sends.</param>
/// <param name="To">Target peer set by the client; when null the router fans the message out to the room.</param>
public sealed record PeerControlMessage(
    string Topic,
    string Payload,
    PeerId? From = null,
    PeerId? To = null
) : SignalingMessage;
