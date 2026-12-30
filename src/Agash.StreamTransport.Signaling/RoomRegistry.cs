using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Signaling;

/// <summary>
/// The room registry: creates rooms, mints peer ids, and garbage-collects rooms once their last peer
/// leaves. Thread-safe; a single registry backs the whole router.
/// </summary>
internal sealed partial class RoomRegistry(
    ILogger logger,
    SignalingMetrics metrics,
    TimeProvider timeProvider
)
{
    private readonly ConcurrentDictionary<string, Room> _rooms = new(StringComparer.Ordinal);

    // The rooms made ahead of their publisher, oldest first; guarded by itself.
    private readonly Queue<(Room Room, long Created)> _reserved = new();
    private long _nextPeerId;

    /// <summary>Gets how long a room made ahead of its publisher waits for somebody to join.</summary>
    internal static TimeSpan UnusedLifetime { get; } = TimeSpan.FromHours(1);

    public PeerId MintPeerId() => new(Interlocked.Increment(ref _nextPeerId));

    /// <summary>Create a room with a freshly generated, unique code.</summary>
    public Room Create()
    {
        CloseUnused();
        while (true)
        {
            RoomCode code = GenerateCode();
            var room = new Room(code, logger, metrics);
            if (_rooms.TryAdd(code.Value, room))
            {
                Opened(room);
                lock (_reserved)
                {
                    _reserved.Enqueue((room, timeProvider.GetTimestamp()));
                }

                return room;
            }
        }
    }

    /// <summary>Puts a peer into the room with this code.</summary>
    /// <param name="code">The room's code.</param>
    /// <param name="peer">The peer.</param>
    /// <param name="create">
    /// Whether to open the room when there is none. A publisher does: it may have minted the code itself, or be
    /// reconnecting after its room closed.
    /// </param>
    /// <param name="others">The peers that were there before it.</param>
    /// <returns>The room, or null when there is none and none was to be opened.</returns>
    public Room? Join(RoomCode code, Peer peer, bool create, out ImmutableArray<PeerInfo> others)
    {
        while (true)
        {
            if (!_rooms.TryGetValue(code.Value, out Room? room))
            {
                if (!create)
                {
                    others = [];
                    return null;
                }

                room = new Room(code, logger, metrics);
                if (!_rooms.TryAdd(code.Value, room))
                {
                    continue;
                }

                Opened(room);
            }

            if (room.TryJoin(peer, out others))
            {
                return room;
            }

            // Its last peer just left; a new room takes its place.
            Remove(room);
        }
    }

    /// <summary>Takes a peer out of its room, which closes with its last one.</summary>
    /// <param name="room">The room.</param>
    /// <param name="id">The peer's id.</param>
    public void Leave(Room room, PeerId id)
    {
        if (room.Leave(id))
        {
            Remove(room);
        }
    }

    /// <summary>
    /// Generate a short, lowercase, pronounceable room code from a CSPRNG (alternating consonant/vowel).
    /// Six characters give enough entropy for a self-hosted relay; the registry collision-checks anyway.
    /// </summary>
    private static RoomCode GenerateCode()
    {
        ReadOnlySpan<char> consonants = "bcdfghjklmnpqrstvwxz";
        ReadOnlySpan<char> vowels = "aeiouy";
        Span<byte> bytes = stackalloc byte[6];
        RandomNumberGenerator.Fill(bytes);

        Span<char> chars = stackalloc char[6];
        for (int i = 0; i < chars.Length; i++)
        {
            chars[i] =
                (i % 2 == 0)
                    ? consonants[bytes[i] % consonants.Length]
                    : vowels[bytes[i] % vowels.Length];
        }

        return new RoomCode(new string(chars));
    }

    // Rooms nobody joined would otherwise stay for good, and a host may offer them to anyone who asks.
    private void CloseUnused()
    {
        lock (_reserved)
        {
            while (
                _reserved.TryPeek(out (Room Room, long Created) oldest)
                && timeProvider.GetElapsedTime(oldest.Created) >= UnusedLifetime
            )
            {
                _ = _reserved.Dequeue();
                if (oldest.Room.CloseIfUnused())
                {
                    Remove(oldest.Room);
                }
            }
        }
    }

    private void Remove(Room room)
    {
        if (_rooms.TryRemove(new KeyValuePair<string, Room>(room.Code.Value, room)))
        {
            metrics.RoomsActive.Add(-1);
            LogClosed(room.Code.Value);
        }
    }

    private void Opened(Room room)
    {
        metrics.RoomsActive.Add(1);
        LogOpened(room.Code.Value);
    }

    [LoggerMessage(EventId = 2810, Level = LogLevel.Debug, Message = "Room {Room} opened.")]
    private partial void LogOpened(string room);

    [LoggerMessage(
        EventId = 2811,
        Level = LogLevel.Debug,
        Message = "Room {Room} closed: its last peer left, or nobody joined it."
    )]
    private partial void LogClosed(string room);
}
