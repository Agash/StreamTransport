using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;

namespace Agash.StreamTransport.Signaling;

// The instruments. Room codes are invitations, so no tag ever carries one.
internal sealed class SignalingMetrics
{
    private SignalingMetrics(Meter meter)
    {
        RoomsActive = meter.CreateUpDownCounter<long>(
            "streamtransport.signaling.rooms.active",
            "{room}",
            "Rooms open on the router."
        );
        PeersActive = meter.CreateUpDownCounter<long>(
            "streamtransport.signaling.peers.active",
            "{peer}",
            "Peers joined to a room, by role."
        );
        JoinsRefused = meter.CreateCounter<long>(
            "streamtransport.signaling.joins.refused",
            "{join}",
            "Hellos refused, by reason: invalid, version or room_not_found."
        );
        MessagesRouted = meter.CreateCounter<long>(
            "streamtransport.signaling.messages.routed",
            "{message}",
            "Messages forwarded between peers, by type: sdp, ice or control."
        );
        MessagesDropped = meter.CreateCounter<long>(
            "streamtransport.signaling.messages.dropped",
            "{message}",
            "Messages not delivered, by reason: no_target, link_broken or invalid."
        );
    }

    // For routers made without dependency injection.
    public static SignalingMetrics Shared { get; } = new(new Meter(SignalingDiagnostics.MeterName));

    public UpDownCounter<long> RoomsActive { get; }

    public UpDownCounter<long> PeersActive { get; }

    public Counter<long> JoinsRefused { get; }

    public Counter<long> MessagesRouted { get; }

    public Counter<long> MessagesDropped { get; }

    // The instruments of a host's meter factory, which owns the meter, or the shared ones without a factory.
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The factory owns the meter and disposes it."
    )]
    public static SignalingMetrics For(IMeterFactory? meterFactory) =>
        meterFactory is null
            ? Shared
            : new SignalingMetrics(meterFactory.Create(SignalingDiagnostics.MeterName));

    public static KeyValuePair<string, object?> Reason(string reason) =>
        new("streamtransport.reason", reason);

    public static KeyValuePair<string, object?> Type(string type) =>
        new("streamtransport.signaling.message_type", type);

    public static KeyValuePair<string, object?> Role(PeerRole role) =>
        new(
            "streamtransport.signaling.role",
            role == PeerRole.Publisher ? "publisher" : "subscriber"
        );
}
