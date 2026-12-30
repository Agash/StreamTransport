using System.Collections.Immutable;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Signaling;

/// <summary>
/// An in-memory room. Holds the connected peers keyed by id. The router only routes signaling; media
/// flows peer-to-peer via WebRTC and never touches this process.
/// </summary>
internal sealed partial class Room(RoomCode code, ILogger logger, SignalingMetrics metrics)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<PeerId, Peer> _peers = [];
    private bool _joined;
    private bool _closed;

    public RoomCode Code { get; } = code;

    /// <summary>Adds a peer, in one step with reading who is already there.</summary>
    /// <param name="peer">The peer.</param>
    /// <param name="others">The peers that were there before it.</param>
    /// <returns>False when the last peer left and closed the room.</returns>
    public bool TryJoin(Peer peer, out ImmutableArray<PeerInfo> others)
    {
        lock (_gate)
        {
            others = _closed ? [] : [.. _peers.Values.Select(static p => p.Info)];
            _joined |= !_closed;
            return !_closed && _peers.TryAdd(peer.Id, peer);
        }
    }

    /// <summary>Removes a peer, closing the room when it was the last.</summary>
    /// <param name="id">The peer's id.</param>
    /// <returns>Whether the room closed.</returns>
    public bool Leave(PeerId id)
    {
        lock (_gate)
        {
            _closed |= _peers.Remove(id) && _peers.Count == 0;
            return _closed;
        }
    }

    /// <summary>Closes the room when nobody ever joined it.</summary>
    /// <returns>Whether it closed.</returns>
    public bool CloseIfUnused()
    {
        lock (_gate)
        {
            _closed |= !_joined;
            return !_joined;
        }
    }

    public Peer? Find(PeerId id)
    {
        lock (_gate)
        {
            return _peers.GetValueOrDefault(id);
        }
    }

    /// <summary>Send a message to every peer except <paramref name="except"/>.</summary>
    public async ValueTask BroadcastExceptAsync(
        PeerId except,
        SignalingMessage message,
        CancellationToken cancellationToken
    )
    {
        Peer[] others;
        lock (_gate)
        {
            others = [.. _peers.Values.Where(peer => peer.Id != except)];
        }

        foreach (Peer peer in others)
        {
            try
            {
                await peer.SendAsync(message, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // A broken peer link must not abort the broadcast; that peer's own session cleans up.
                metrics.MessagesDropped.Add(1, SignalingMetrics.Reason("link_broken"));
                LogBroadcastFailed(exception, peer.Id);
            }
        }
    }

    [LoggerMessage(
        EventId = 2812,
        Level = LogLevel.Debug,
        Message = "Telling peer {PeerId} about the room failed; its session ends with its connection."
    )]
    private partial void LogBroadcastFailed(Exception exception, PeerId peerId);
}
