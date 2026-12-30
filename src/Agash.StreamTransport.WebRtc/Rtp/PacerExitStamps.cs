using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// Stamps a timing frame's last packet with when it left the pacer: the video-timing extension's pacer exit,
/// counted from the frame's capture time.
/// </summary>
/// <param name="clock">The connection's clock.</param>
internal sealed class PacerExitStamps(ConnectionClock clock)
{
    // Timing packets queued at the pacer, by SSRC and queue number: where their video-timing value is, and the
    // capture time its offsets count from. A few a second; any left behind are cleared in bulk.
    private const int MaximumQueued = 256;
    private readonly ConcurrentDictionary<long, (int At, ulong Capture)> _queued = new();

    /// <summary>Notes a timing packet as it is queued.</summary>
    /// <param name="ssrc">The stream.</param>
    /// <param name="queueNumber">What stands in the sequence number's place while it is queued.</param>
    /// <param name="at">Where the packet's video-timing value starts.</param>
    /// <param name="capture">The frame's capture time, as NTP time.</param>
    public void OnQueued(uint ssrc, ushort queueNumber, int at, ulong capture)
    {
        if (_queued.Count > MaximumQueued)
        {
            _queued.Clear();
        }

        _queued[Key(ssrc, queueNumber)] = (at, capture);
    }

    /// <summary>Writes the pacer exit into a timing packet, before it is protected.</summary>
    /// <param name="packet">The packet.</param>
    /// <param name="ssrc">Its stream.</param>
    /// <param name="queueNumber">The number it was queued under.</param>
    public void OnLeaving(Span<byte> packet, uint ssrc, ushort queueNumber)
    {
        if (
            _queued.IsEmpty
            || !_queued.TryRemove(Key(ssrc, queueNumber), out (int At, ulong Capture) stamp)
        )
        {
            return;
        }

        BinaryPrimitives.WriteUInt16BigEndian(
            packet[(stamp.At + VideoTiming.PacerExitOffset)..],
            VideoTiming.Delta(ConnectionClock.NtpDifference(stamp.Capture, clock.NtpNow))
        );
    }

    private static long Key(uint ssrc, ushort number) => ((long)ssrc << 16) | number;
}
