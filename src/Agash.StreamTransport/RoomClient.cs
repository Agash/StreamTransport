using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net.WebSockets;

namespace Agash.StreamTransport;

/// <summary>
/// The client end of the room protocol. Connects to a relay (or a host's own hub) over one duplex
/// link, performs the hello/welcome handshake, surfaces peer join/leave, and multiplexes the single link
/// into a per-peer <see cref="ISignalingChannel"/>, so each media session with a peer negotiates over
/// its own channel: a publisher opens a session per subscriber that joins, a subscriber one with the
/// publisher.
/// </summary>
public sealed class RoomClient : IMediaRoom
{
    private readonly IDuplexSignalingTransport _transport;
    private readonly bool _ownsTransport;
    private readonly ConcurrentDictionary<long, PeerSignalingChannel> _channels = new();
    private readonly ConcurrentDictionary<long, PeerInfo> _peers = new();
    private readonly TaskCompletionSource<WelcomeMessage> _welcome = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly CancellationTokenSource _cts = new();
    private Task? _pump;

    private RoomClient(IDuplexSignalingTransport transport, bool ownsTransport)
    {
        _transport = transport;
        _ownsTransport = ownsTransport;
    }

    /// <summary>Raised when another peer joins the room.</summary>
    public event EventHandler<PeerInfo>? PeerJoined;

    /// <summary>Raised when another peer leaves the room.</summary>
    public event EventHandler<PeerId>? PeerLeft;

    /// <summary>
    /// Raised for each inbound <see cref="PeerControlMessage"/> - the generic application-level channel that
    /// rides the same signaling link as SDP/ICE. <see cref="PeerControlMessage.From"/> is the sender. A host
    /// can use this for arbitrary inter-client messaging; the media layer uses it to negotiate
    /// per-stream options (e.g. <c>stream.alpha</c>) before the offer.
    /// </summary>
    public event EventHandler<PeerControlMessage>? ControlReceived;

    /// <summary>Gets this peer's id, assigned by the router on welcome.</summary>
    public PeerId Self { get; private set; }

    /// <summary>Gets the room state from welcome: existing peers and the ICE servers to use.</summary>
    public RoomState State { get; private set; } = new(default, [], []);

    /// <summary>Gets the ICE servers the router provisioned for this peer (STUN, plus any TURN with credentials).</summary>
    public ImmutableArray<IceServer> IceServers => State.IceServers;

    /// <summary>
    /// Gets the peers currently in the room (other than this one), kept live as peers join and leave. Prefer
    /// this over <see cref="State"/>.<see cref="RoomState.Peers"/>, which is only the snapshot from join.
    /// </summary>
    public ImmutableArray<PeerInfo> Peers => [.. _peers.Values];

    /// <summary>
    /// Connect to a relay's WebSocket signaling endpoint, join <paramref name="room"/> as
    /// <paramref name="role"/>, and complete the welcome handshake. Convenience over
    /// <see cref="JoinAsync"/> for the
    /// common case; the client owns and closes the socket.
    /// </summary>
    /// <param name="relayWebSocketUrl">
    /// The relay's endpoint: <c>wss</c>, or <c>ws</c> to this machine's loopback. The link carries the
    /// DTLS fingerprints the media's authentication rests on (RFC 8827 section 6), the ICE passwords and
    /// the relay's TURN credentials, so it has to be encrypted and the relay authenticated.
    /// </param>
    /// <param name="room">The room to join.</param>
    /// <param name="role">This peer's role in it.</param>
    /// <param name="allowInsecureWebSocket">
    /// Allows <c>ws</c> to a host other than loopback, for a relay on a trusted test network only.
    /// </param>
    /// <param name="cancellationToken">Cancels connecting and joining.</param>
    /// <returns>The joined client.</returns>
    /// <exception cref="ArgumentException">The URL is plain <c>ws</c> to another host and that is not allowed.</exception>
    public static async Task<RoomClient> ConnectAsync(
        Uri relayWebSocketUrl,
        RoomCode room,
        PeerRole role,
        bool allowInsecureWebSocket = false,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(relayWebSocketUrl);
        if (
            relayWebSocketUrl.Scheme != Uri.UriSchemeWss
            && !(
                relayWebSocketUrl.Scheme == Uri.UriSchemeWs
                && (relayWebSocketUrl.IsLoopback || allowInsecureWebSocket)
            )
        )
        {
            throw new ArgumentException(
                $"Signaling goes over wss; {relayWebSocketUrl.GetLeftPart(UriPartial.Authority)} is not.",
                nameof(relayWebSocketUrl)
            );
        }

        var socket = new ClientWebSocket();
        try
        {
            await socket.ConnectAsync(relayWebSocketUrl, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        var transport = new WebSocketSignalingTransport(socket, ownsSocket: true);
        var client = new RoomClient(transport, ownsTransport: true);
        return await client.StartAsync(room, role, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Join <paramref name="room"/> as <paramref name="role"/> over an already-connected duplex signaling
    /// transport, and complete the welcome handshake. Use this to bind the room client to a non-WebSocket
    /// link - for example plugging in a SignalR connection. The caller owns the transport's
    /// lifetime; disposing this client does not dispose the supplied transport.
    /// </summary>
    public static Task<RoomClient> JoinAsync(
        IDuplexSignalingTransport transport,
        RoomCode room,
        PeerRole role,
        CancellationToken cancellationToken = default
    )
    {
        var client = new RoomClient(transport, ownsTransport: false);
        return client.StartAsync(room, role, cancellationToken);
    }

    /// <summary>
    /// The signaling channel for the media session with <paramref name="peer"/>, created on first use.
    /// </summary>
    public ISignalingChannel ChannelFor(PeerId peer) =>
        _channels.GetOrAdd(
            peer.Value,
            static (id, self) => new PeerSignalingChannel(self, new PeerId(id)),
            this
        );

    /// <summary>
    /// Send a generic control message over the signaling link. Addressed to <paramref name="to"/> when given,
    /// otherwise fanned out to the rest of the room by the router. Ordered relative to SDP/ICE on the same
    /// link, so a control message sent before an offer is observed before that offer on the far side.
    /// </summary>
    public Task SendControlAsync(
        string topic,
        string payload,
        PeerId? to = null,
        CancellationToken cancellationToken = default
    ) =>
        _transport
            .SendAsync(new PeerControlMessage(topic, payload, To: to), cancellationToken)
            .AsTask();

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);

        if (_pump is not null)
        {
            // What stopped it reached JoinAsync, or ended the room as a closed link does.
            await _pump.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        // Only dispose the transport (and its socket) when we created it; a caller-supplied transport
        // (e.g. a host's SignalR link) is the caller's to dispose.
        if (_ownsTransport)
        {
            await _transport.DisposeAsync().ConfigureAwait(false);
        }

        _cts.Dispose();
    }

    internal ValueTask SendToAsync(
        PeerId target,
        SignalingMessage message,
        CancellationToken cancellationToken
    ) => _transport.SendAsync(message, cancellationToken);

    private async Task<RoomClient> StartAsync(
        RoomCode room,
        PeerRole role,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await JoinCoreAsync(room, role, cancellationToken).ConfigureAwait(false);
            return this;
        }
        catch
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // Reads the link until it closes. A room that was not joined by then never will be.
    private async Task PumpAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (
                SignalingMessage message in _transport
                    .ReceiveAsync(cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                await OnMessageAsync(message, cancellationToken).ConfigureAwait(false);
            }

            _ = _welcome.TrySetException(
                new IOException("The signaling link closed before the room was joined.")
            );
        }
        catch (Exception exception)
        {
            _ = _welcome.TrySetException(exception);
            throw;
        }
    }

    private async Task JoinCoreAsync(
        RoomCode room,
        PeerRole role,
        CancellationToken cancellationToken
    )
    {
        _pump = PumpAsync(_cts.Token);
        await _transport
            .SendAsync(new HelloMessage(SignalingProtocol.Version, role, room), cancellationToken)
            .ConfigureAwait(false);

        WelcomeMessage welcome = await _welcome
            .Task.WaitAsync(cancellationToken)
            .ConfigureAwait(false);
        Self = welcome.PeerId;
        State = welcome.RoomState;
        foreach (PeerInfo peer in welcome.RoomState.Peers)
        {
            _peers[peer.PeerId.Value] = peer;
        }
    }

    private async Task OnMessageAsync(SignalingMessage message, CancellationToken cancellationToken)
    {
        switch (message)
        {
            case WelcomeMessage welcome:
                _welcome.TrySetResult(welcome);
                break;
            case PeerJoinedMessage joined:
                _peers[joined.Peer.PeerId.Value] = joined.Peer;
                PeerJoined?.Invoke(this, joined.Peer);
                break;
            case PeerLeftMessage left:
                _peers.TryRemove(left.PeerId.Value, out _);
                if (_channels.TryRemove(left.PeerId.Value, out PeerSignalingChannel? channel))
                {
                    await channel.DisposeAsync().ConfigureAwait(false);
                }

                PeerLeft?.Invoke(this, left.PeerId);
                break;
            case SdpMessage { From: { } from } sdp:
                await ((PeerSignalingChannel)ChannelFor(from))
                    .DeliverAsync(new SessionDescription(sdp.Kind, sdp.Sdp), cancellationToken)
                    .ConfigureAwait(false);
                break;
            case IceMessage { From: { } from } ice:
                await ((PeerSignalingChannel)ChannelFor(from))
                    .DeliverAsync(
                        new IceCandidateInit(ice.Candidate, ice.SdpMid, ice.SdpMLineIndex),
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                break;
            case PeerControlMessage control:
                ControlReceived?.Invoke(this, control);
                break;
            case SignalingErrorMessage error:
                _welcome.TrySetException(
                    new InvalidOperationException($"Signaling error {error.Code}: {error.Detail}")
                );
                break;
            default:
                break;
        }
    }
}
