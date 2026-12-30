using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Signaling;

/// <summary>
/// An in-memory room. Holds the connected peers keyed by id. The router only routes signaling; media
/// flows peer-to-peer via WebRTC and never touches this process.
/// </summary>
internal sealed partial class Room(RoomCode code, ILogger logger, SignalingMetrics metrics)
{
    private readonly ConcurrentDictionary<PeerId, Peer> _peers = new();

    public RoomCode Code { get; } = code;

    public bool IsEmpty => _peers.IsEmpty;

    public void Add(Peer peer) => _peers[peer.Id] = peer;

    public void Remove(PeerId id) => _peers.TryRemove(id, out _);

    public ISignalingPeerTransport? TransportFor(PeerId id) =>
        _peers.TryGetValue(id, out Peer? peer) ? peer.Transport : null;

    public ImmutableArray<PeerInfo> Snapshot() => [.. _peers.Values.Select(static p => p.Info)];

    /// <summary>Send a message to every peer except <paramref name="except"/>.</summary>
    public async ValueTask BroadcastExceptAsync(
        PeerId except,
        SignalingMessage message,
        CancellationToken cancellationToken
    )
    {
        foreach (Peer peer in _peers.Values)
        {
            if (peer.Id == except)
            {
                continue;
            }

            try
            {
                await peer.Transport.SendAsync(message, cancellationToken).ConfigureAwait(false);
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
