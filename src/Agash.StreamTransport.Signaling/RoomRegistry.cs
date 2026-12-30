using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Signaling;

/// <summary>
/// The room registry: creates rooms, mints peer ids, and garbage-collects rooms once their last peer
/// leaves. Thread-safe; a single registry backs the whole router.
/// </summary>
internal sealed partial class RoomRegistry(ILogger logger, SignalingMetrics metrics)
{
    private readonly ConcurrentDictionary<string, Room> _rooms = new(StringComparer.Ordinal);
    private long _nextPeerId;

    public PeerId MintPeerId() => new(Interlocked.Increment(ref _nextPeerId));

    /// <summary>Create a room with a freshly generated, unique code.</summary>
    public Room Create()
    {
        while (true)
        {
            RoomCode code = GenerateCode();
            var room = new Room(code, logger, metrics);
            if (_rooms.TryAdd(code.Value, room))
            {
                Opened(room);
                return room;
            }
        }
    }

    public Room? Get(RoomCode code) => _rooms.TryGetValue(code.Value, out Room? room) ? room : null;

    /// <summary>
    /// Get the room with this code, creating it if absent. Used for a publisher joining: the publisher
    /// owns its room and may have minted the code itself, or be reconnecting after a transient drop that
    /// GC'd the room.
    /// </summary>
    public Room GetOrCreate(RoomCode code)
    {
        while (true)
        {
            if (_rooms.TryGetValue(code.Value, out Room? existing))
            {
                return existing;
            }

            var room = new Room(code, logger, metrics);
            if (_rooms.TryAdd(code.Value, room))
            {
                Opened(room);
                return room;
            }
        }
    }

    /// <summary>Remove the room if it has no peers left. Idempotent.</summary>
    public void RemoveIfEmpty(RoomCode code)
    {
        if (_rooms.TryGetValue(code.Value, out Room? room) && room.IsEmpty)
        {
            // Re-check emptiness under the removal to avoid evicting a room a peer just joined.
            if (_rooms.TryRemove(new KeyValuePair<string, Room>(code.Value, room)))
            {
                metrics.RoomsActive.Add(-1);
                LogClosed(code.Value);
            }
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
        Message = "Room {Room} closed with its last peer."
    )]
    private partial void LogClosed(string room);
}
