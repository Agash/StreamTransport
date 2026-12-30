namespace Agash.StreamTransport;

/// <summary>
/// The transport-agnostic signaling broker: it owns the room registry, mints peer ids, routes SDP/ICE
/// between peers in a room, and announces joins/leaves. A host binds it to a concrete transport (the
/// relay's WebSocket endpoint, or a host's SignalR hub) by implementing
/// <see cref="ISignalingPeerTransport"/> per connection. Join rule: a <see cref="PeerRole.Publisher"/>
/// creates the room if its code is unknown (so a publisher owns its room and survives reconnects); a
/// <see cref="PeerRole.Subscriber"/> joining an unknown code is rejected with
/// <see cref="SignalingErrorCode.RoomNotFound"/>.
/// </summary>
public interface ISignalingRouter
{
    /// <summary>
    /// Pre-mint an empty room and return its code, for a host that wants to display the code before the
    /// publisher connects. Optional: publishers also create their room implicitly on join.
    /// A room nobody joins within an hour may be closed; its code then works like any other new one.
    /// </summary>
    RoomCode CreateRoom();

    /// <summary>
    /// Begin a signaling session for a newly connected peer. The returned session accepts inbound
    /// messages via <see cref="ISignalingSession.ReceiveAsync"/> and pushes outbound messages through
    /// <paramref name="transport"/>.
    /// </summary>
    ISignalingSession Connect(ISignalingPeerTransport transport);
}
