namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>
/// Times a gap in received video: how long NACK and RTX (RFC 4585, RFC 4588) get to fill it before a keyframe is asked
/// for. A keyframe costs many times the packet it replaces, so a repair gets the time it takes on this path.
/// </summary>
/// <param name="time">The clock.</param>
internal sealed class GapWatch(TimeProvider time)
{
    // The first repair takes a round trip and a second one, asked for a round trip later, takes two; the rest is for
    // jitter and the sender's queue.
    private const double RoundTrips = 2.5;

    // The least time, for paths so short that scheduling takes longer than the round trip.
    private static readonly TimeSpan _least = TimeSpan.FromMilliseconds(100);

    private long? _since;

    /// <summary>Takes whether there is a gap now.</summary>
    /// <param name="gap">Whether packets wait behind a missing one.</param>
    /// <param name="roundTrip">How long a repair takes to come.</param>
    /// <returns>Whether the gap has outlasted its repairs. It is timed anew after that.</returns>
    public bool HasOutlasted(bool gap, TimeSpan roundTrip)
    {
        if (!gap)
        {
            _since = null;
            return false;
        }

        long now = time.GetTimestamp();
        TimeSpan patience = roundTrip * RoundTrips;
        if (time.GetElapsedTime(_since ??= now, now) < (patience > _least ? patience : _least))
        {
            return false;
        }

        _since = null;
        return true;
    }

    /// <summary>A keyframe was asked for on other grounds: the gap is timed anew.</summary>
    public void Reset() => _since = null;
}
