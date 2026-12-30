using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// The packets of one received stream that are missing: the highest sequence number seen and those below it
/// that did not arrive, each with how often and when it was asked for (RFC 4585 generic NACK). Follows
/// libwebrtc's <c>NackRequester</c>. Not thread-safe.
/// </summary>
internal sealed class MissingPackets
{
    // libwebrtc's bounds: the set falls back to a keyframe when it grows past kMaxNackPackets or a packet was
    // asked for kMaxNackRetries times, and a forward jump beyond kMaxPacketAge is a reset, not loss.
    private const int MaxNackEntries = 1000;
    private const int MaxNackRetries = 100;
    private const int MaxNackPacketAge = 10_000;

    private readonly Dictionary<ushort, Request> _missing = [];
    private int _highest = -1;

    /// <summary>Notes a received packet.</summary>
    /// <param name="sequence">Its sequence number.</param>
    /// <param name="nowMicros">The time.</param>
    /// <param name="nackNow">Receives the packets now found missing, to ask for at once.</param>
    /// <param name="keyframe">Whether too much is missing to ask for packet by packet.</param>
    public void OnReceived(ushort sequence, long nowMicros, List<ushort> nackNow, out bool keyframe)
    {
        keyframe = false;
        if (_highest < 0)
        {
            _highest = sequence;
            return;
        }

        ushort forwardDistance = (ushort)(sequence - (ushort)_highest);
        if (forwardDistance == 0)
        {
            return; // duplicate of the highest sequence.
        }

        if (forwardDistance < 0x8000)
        {
            // Forward progress. A jump larger than the age cap is a reset/seek, not 60k lost packets.
            if (forwardDistance > MaxNackPacketAge)
            {
                _missing.Clear();
                _highest = sequence;
                keyframe = true;
                return;
            }

            for (ushort missing = (ushort)(_highest + 1); missing != sequence; missing++)
            {
                if (_missing.TryAdd(missing, new Request(0, nowMicros)))
                {
                    nackNow.Add(missing);
                }
            }

            _highest = sequence;
        }
        else
        {
            // A sequence at or behind the highest: a late, reordered, or RTX-recovered packet. Clear it from
            // the missing set - it is no longer lost.
            _missing.Remove(sequence);
        }

        if (_missing.Count > MaxNackEntries)
        {
            // The receiver has fallen too far behind to recover packet-by-packet; ask for a fresh keyframe.
            _missing.Clear();
            keyframe = true;
        }
    }

    /// <summary>Forgets what is missing up to a sequence number, that one included.</summary>
    /// <param name="sequence">The sequence number.</param>
    public void ClearUpTo(ushort sequence)
    {
        foreach (ushort missing in _missing.Keys)
        {
            if ((short)(sequence - missing) >= 0)
            {
                _ = _missing.Remove(missing);
            }
        }
    }

    /// <summary>The packets to ask for again.</summary>
    /// <param name="nowMicros">The time.</param>
    /// <param name="intervalMicros">The least time between two requests for a packet.</param>
    /// <param name="resend">Receives them.</param>
    /// <param name="keyframe">Whether a packet was given up on.</param>
    public void GetDueResends(
        long nowMicros,
        long intervalMicros,
        List<ushort> resend,
        out bool keyframe
    )
    {
        keyframe = false;
        if (_missing.Count == 0)
        {
            return;
        }

        List<ushort>? exhausted = null;
        foreach ((ushort sequence, Request entry) in _missing)
        {
            if (nowMicros - entry.LastSentMicros < intervalMicros)
            {
                continue;
            }

            if (entry.Retries >= MaxNackRetries)
            {
                (exhausted ??= []).Add(sequence);
                keyframe = true;
                continue;
            }

            _missing[sequence] = new Request(entry.Retries + 1, nowMicros);
            resend.Add(sequence);
        }

        if (exhausted is not null)
        {
            foreach (ushort sequence in exhausted)
            {
                _missing.Remove(sequence);
            }
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Request(int Retries, long LastSentMicros);
}
