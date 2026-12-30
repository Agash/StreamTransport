using System.Collections.Immutable;
using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Signaling;

/// <summary>
/// One peer's signaling session. Handles the hello handshake, then routes SDP/ICE to the addressed peer
/// and announces join/leave. The host transport feeds inbound messages through
/// <see cref="ReceiveAsync"/> and disposes the session when the connection closes.
/// </summary>
internal sealed partial class RouterSession(
    RoomRegistry rooms,
    IIceServerProvider iceServers,
    ISignalingPeerTransport transport,
    ILogger logger,
    SignalingMetrics metrics
) : ISignalingSession
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Room? _room;
    private PeerRole _role;
    private bool _disposed;

    public PeerId? PeerId { get; private set; }

    public async ValueTask ReceiveAsync(
        SignalingMessage message,
        CancellationToken cancellationToken = default
    )
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            if (PeerId is null)
            {
                await HandleHelloAsync(message, cancellationToken).ConfigureAwait(false);
                return;
            }

            switch (message)
            {
                case SdpMessage sdp:
                    await RouteAsync(sdp.To, sdp with { From = PeerId }, "sdp", cancellationToken)
                        .ConfigureAwait(false);
                    break;
                case IceMessage ice:
                    await RouteAsync(ice.To, ice with { From = PeerId }, "ice", cancellationToken)
                        .ConfigureAwait(false);
                    break;
                case PeerControlMessage control:
                    // Addressed control goes to the one peer; an unaddressed one fans out to the rest of the room.
                    if (control.To is not null)
                    {
                        await RouteAsync(
                                control.To,
                                control with
                                {
                                    From = PeerId,
                                },
                                "control",
                                cancellationToken
                            )
                            .ConfigureAwait(false);
                    }
                    else if (_room is not null)
                    {
                        await _room
                            .BroadcastExceptAsync(
                                PeerId.Value,
                                control with
                                {
                                    From = PeerId,
                                },
                                cancellationToken
                            )
                            .ConfigureAwait(false);
                    }

                    break;
                default:
                    // Welcome / PeerJoined / PeerLeft / a second Hello are not valid inbound from a peer.
                    metrics.MessagesDropped.Add(1, SignalingMetrics.Reason("invalid"));
                    LogInvalidMessage(PeerId.Value, message.GetType().Name);
                    break;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (PeerId is { } id && _room is { } room)
            {
                rooms.Leave(room, id);
                metrics.PeersActive.Add(-1, SignalingMetrics.Role(_role));
                LogLeft(id);
                await room.BroadcastExceptAsync(id, new PeerLeftMessage(id), CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private async ValueTask HandleHelloAsync(
        SignalingMessage message,
        CancellationToken cancellationToken
    )
    {
        if (message is not HelloMessage hello)
        {
            metrics.JoinsRefused.Add(1, SignalingMetrics.Reason("invalid"));
            LogJoinRefused("the first message was not a hello");
            await transport
                .SendAsync(
                    new SignalingErrorMessage(
                        SignalingErrorCode.InvalidMessage,
                        "expected a hello message first"
                    ),
                    cancellationToken
                )
                .ConfigureAwait(false);
            return;
        }

        if (hello.ProtocolVersion != SignalingProtocol.Version)
        {
            metrics.JoinsRefused.Add(1, SignalingMetrics.Reason("version"));
            LogJoinRefused(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"protocol v{hello.ProtocolVersion}, router v{SignalingProtocol.Version}"
                )
            );
            await transport
                .SendAsync(
                    new SignalingErrorMessage(
                        SignalingErrorCode.VersionMismatch,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"router speaks v{SignalingProtocol.Version}, client sent v{hello.ProtocolVersion}"
                        )
                    ),
                    cancellationToken
                )
                .ConfigureAwait(false);
            return;
        }

        // Publishers create-or-join their room; subscribers may only join an existing one.
        PeerId id = rooms.MintPeerId();
        var peer = new Peer(id, hello.Role, transport);
        Room? room = rooms.Join(
            hello.Room,
            peer,
            create: hello.Role == PeerRole.Publisher,
            out ImmutableArray<PeerInfo> others
        );

        if (room is null)
        {
            metrics.JoinsRefused.Add(1, SignalingMetrics.Reason("room_not_found"));
            LogJoinRefused("no such room");
            LogUnknownRoom(hello.Room.Value);
            await transport
                .SendAsync(
                    new SignalingErrorMessage(
                        SignalingErrorCode.RoomNotFound,
                        $"no room with code {hello.Room.Value}"
                    ),
                    cancellationToken
                )
                .ConfigureAwait(false);
            return;
        }

        PeerId = id;
        _room = room;
        _role = hello.Role;
        metrics.PeersActive.Add(1, SignalingMetrics.Role(hello.Role));
        LogJoined(id, hello.Role);
        LogJoinedRoom(id, room.Code.Value);

        await peer.WelcomeAsync(
                new WelcomeMessage(
                    id,
                    new RoomState(room.Code, others, iceServers.GetIceServersForPeer())
                ),
                cancellationToken
            )
            .ConfigureAwait(false);
        await room.BroadcastExceptAsync(
                id,
                new PeerJoinedMessage(new PeerInfo(id, hello.Role)),
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    private async ValueTask RouteAsync(
        PeerId? target,
        SignalingMessage message,
        string type,
        CancellationToken cancellationToken
    )
    {
        if (target is null || _room is null)
        {
            metrics.MessagesDropped.Add(1, SignalingMetrics.Reason("no_target"));
            return;
        }

        Peer? peer = _room.Find(target.Value);
        if (peer is null)
        {
            // A disconnect that raced the message, or a peer naming one that is not in its room.
            metrics.MessagesDropped.Add(1, SignalingMetrics.Reason("no_target"));
            // ! A session in a room has its id.
            LogNoTarget(PeerId!.Value, target.Value, type);
            return;
        }

        try
        {
            await peer.SendAsync(message, cancellationToken).ConfigureAwait(false);
            metrics.MessagesRouted.Add(1, SignalingMetrics.Type(type));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The target's link is broken; its own session cleans up when its connection ends.
            metrics.MessagesDropped.Add(1, SignalingMetrics.Reason("link_broken"));
            // ! A session in a room has its id.
            LogForwardFailed(exception, PeerId!.Value, target.Value, type);
        }
    }

    [LoggerMessage(
        EventId = 2800,
        Level = LogLevel.Information,
        Message = "Peer {PeerId} joined a room as {Role}."
    )]
    private partial void LogJoined(PeerId peerId, PeerRole role);

    [LoggerMessage(
        EventId = 2801,
        Level = LogLevel.Debug,
        Message = "Peer {PeerId} is in room {Room}."
    )]
    private partial void LogJoinedRoom(PeerId peerId, string room);

    [LoggerMessage(
        EventId = 2802,
        Level = LogLevel.Information,
        Message = "Peer {PeerId} left its room."
    )]
    private partial void LogLeft(PeerId peerId);

    [LoggerMessage(
        EventId = 2803,
        Level = LogLevel.Warning,
        Message = "A join was refused: {Reason}."
    )]
    private partial void LogJoinRefused(string reason);

    [LoggerMessage(
        EventId = 2804,
        Level = LogLevel.Debug,
        Message = "A join named room {Room}, which does not exist."
    )]
    private partial void LogUnknownRoom(string room);

    [LoggerMessage(
        EventId = 2805,
        Level = LogLevel.Debug,
        Message = "Peer {PeerId} sent {Type} for peer {Target}, which is not in its room; dropped."
    )]
    private partial void LogNoTarget(PeerId peerId, PeerId target, string type);

    [LoggerMessage(
        EventId = 2806,
        Level = LogLevel.Debug,
        Message = "Forwarding {Type} from peer {PeerId} to peer {Target} failed; its session ends with its connection."
    )]
    private partial void LogForwardFailed(
        Exception exception,
        PeerId peerId,
        PeerId target,
        string type
    );

    [LoggerMessage(
        EventId = 2807,
        Level = LogLevel.Warning,
        Message = "Peer {PeerId} sent {MessageType}, which only the router sends; dropped."
    )]
    private partial void LogInvalidMessage(PeerId peerId, string messageType);
}
