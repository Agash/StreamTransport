using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// Capture timestamps by the pts they went into FFmpeg with, for what comes out. A real-time stream has no B-frames, so
/// output is in input order and the ring is short.
/// </summary>
internal sealed class TimestampRing
{
    private readonly (long Pts, MediaTimestamp Timestamp)[] _entries = new (long, MediaTimestamp)[
        64
    ];
    private int _next;

    /// <summary>Remembers a frame's timestamp.</summary>
    /// <param name="pts">The pts it goes in with.</param>
    /// <param name="timestamp">Its timestamp.</param>
    public void Add(long pts, MediaTimestamp timestamp)
    {
        _entries[_next] = (pts, timestamp);
        _next = (_next + 1) % _entries.Length;
    }

    /// <summary>The timestamp of what went in with a pts.</summary>
    /// <param name="pts">The pts.</param>
    /// <returns>The timestamp; one made from the pts for one no longer known.</returns>
    public MediaTimestamp Find(long pts)
    {
        foreach ((long entryPts, MediaTimestamp timestamp) in _entries)
        {
            if (entryPts == pts)
            {
                return timestamp;
            }
        }

        return MediaTimestamp.Observed(CodecTime.ToMediaTime(pts));
    }
}
