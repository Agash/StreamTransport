namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>
/// The offset between the two sides' wall clocks, from the peer's sender reports: each report's NTP time
/// against when it arrived, less half the round trip (RFC 3550 section 6.4.1, as libwebrtc's remote NTP time
/// estimator does). It is the median of the last few, so one report delayed by a queue does not move it.
/// </summary>
internal sealed class PeerClock
{
    private const int SampleCount = 9;

    private readonly Lock _gate = new();
    private readonly Queue<long> _samples = new();
    private long? _offsetTicks;

    /// <summary>Gets this side's wall clock less the peer's; null before a report has arrived.</summary>
    public TimeSpan? Offset
    {
        get
        {
            lock (_gate)
            {
                return _offsetTicks is { } ticks ? TimeSpan.FromTicks(ticks) : null;
            }
        }
    }

    /// <summary>Takes a sender report as one sample.</summary>
    /// <param name="sent">The report's NTP time, on the peer's clock.</param>
    /// <param name="arrived">When it arrived, as NTP time on this side's clock.</param>
    /// <param name="roundTrip">The round trip.</param>
    public void OnSenderReport(ulong sent, ulong arrived, TimeSpan roundTrip)
    {
        long sample = (ConnectionClock.NtpDifference(sent, arrived) - (roundTrip / 2)).Ticks;
        lock (_gate)
        {
            _samples.Enqueue(sample);
            while (_samples.Count > SampleCount)
            {
                _ = _samples.Dequeue();
            }

            long[] sorted = [.. _samples];
            Array.Sort(sorted);
            _offsetTicks = sorted[sorted.Length / 2];
        }
    }
}
