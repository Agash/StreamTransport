namespace Agash.StreamTransport.Adaptation;

/// <summary>
/// The pacing decisions, apart from threads and clocks: every call is given the time, so tests step it
/// directly. Audio goes first and never waits, and may drive the budget negative. The other classes wait
/// for one token bucket at the pacing rate, retransmissions first, then video, repair and probes. While
/// packets wait, budget a late wake-up saved is capped at a short burst, and never below the packet
/// waiting; budget saved while nothing waited is one packet's worth, so a frame starts paced instead of
/// with a burst, which an L4S queue marks at a millisecond. A standing queue drains at whatever rate
/// empties it within <see cref="MaxQueueDelay"/>.
/// </summary>
internal sealed class PacingQueue
{
    /// <summary>The longest a queued packet waits before the queue drains faster than the rate.</summary>
    public static readonly TimeSpan MaxQueueDelay = TimeSpan.FromMilliseconds(250);

    // The least a paced packet sleeps, so what became due meanwhile goes out together: waking for every packet costs
    // more than sending it. draft-ietf-ccwg-rfc8298bis-screamv2 section 4.3 allows small bursts for this. An L4S queue
    // limits how long they may be: on a 10 Mbit/s one that marks at a millisecond, bursts of 2 ms kept the rate of
    // single packets, and bursts of 5 ms lost 40 % of it.
    private static readonly TimeSpan _burstInterval = TimeSpan.FromMilliseconds(2);

    // More than the interval, so a wake-up that comes late loses no budget.
    private static readonly TimeSpan _maxBurst = TimeSpan.FromMilliseconds(5);

    // While the send window is closed the queue looks again this often, besides being woken by feedback.
    private static readonly TimeSpan _gateRecheck = TimeSpan.FromMilliseconds(10);

    private readonly Queue<PacedPacket> _audio = new();

    // Retransmission, video, repair and probes, in the order they go.
    private readonly Queue<(PacedPacket Packet, TimeSpan Enqueued)>[] _paced =
    [
        new(),
        new(),
        new(),
        new(),
    ];
    private long _pacedBytes;
    private double _budgetBytes;
    private TimeSpan _lastRefill;

    /// <summary>Gets or sets the pacing rate; zero sends without pacing.</summary>
    public long BitsPerSecond { get; set; }

    /// <summary>Gets or initializes bytes each packet costs beyond its own length on the wire (headers, authentication tags).</summary>
    public int PacketOverhead { get; init; }

    /// <summary>Gets or sets whether a packet other than audio may go now (the congestion controller's send window).</summary>
    public Func<int, bool>? Gate { get; set; }

    /// <summary>How long the oldest packet waiting behind the rate or the window has waited.</summary>
    /// <param name="now">The time on the pacer's clock.</param>
    /// <returns>The wait, or zero when none waits.</returns>
    public TimeSpan QueueDelay(TimeSpan now)
    {
        TimeSpan oldest = now;
        foreach (Queue<(PacedPacket Packet, TimeSpan Enqueued)> queue in _paced)
        {
            if (
                queue.TryPeek(out (PacedPacket Packet, TimeSpan Enqueued) head)
                && head.Enqueued < oldest
            )
            {
                oldest = head.Enqueued;
            }
        }

        return now - oldest;
    }

    /// <summary>How long the oldest packet of a class has waited.</summary>
    /// <param name="trafficClass">The class; audio never waits.</param>
    /// <param name="now">The time on the pacer's clock.</param>
    /// <returns>The wait, or zero when none waits.</returns>
    public TimeSpan QueueDelay(TrafficClass trafficClass, TimeSpan now) =>
        trafficClass != TrafficClass.Audio
        && _paced[(int)trafficClass - 1].TryPeek(out (PacedPacket Packet, TimeSpan Enqueued) oldest)
            ? now - oldest.Enqueued
            : TimeSpan.Zero;

    /// <summary>Gives back the budget of a packet that was not sent after all.</summary>
    /// <param name="packet">The packet.</param>
    public void Refund(PacedPacket packet) => _budgetBytes += Cost(packet);

    /// <summary>Takes every waiting packet of a class, for returning their buffers.</summary>
    /// <param name="trafficClass">The class.</param>
    /// <returns>The packets.</returns>
    public IEnumerable<PacedPacket> Take(TrafficClass trafficClass)
    {
        Queue<(PacedPacket Packet, TimeSpan Enqueued)> queue = _paced[(int)trafficClass - 1];
        while (queue.TryDequeue(out (PacedPacket Packet, TimeSpan) next))
        {
            _pacedBytes -= Cost(next.Packet);
            yield return next.Packet;
        }
    }

    public void Enqueue(PacedPacket packet, TimeSpan now)
    {
        if (packet.Class == TrafficClass.Audio)
        {
            _audio.Enqueue(packet);
            return;
        }

        int cost = Cost(packet);
        if (_pacedBytes == 0 && BitsPerSecond > 0)
        {
            // Nothing was waiting: the time since the last refill was idle, not a late wake-up.
            double elapsed = Math.Max((now - _lastRefill).TotalSeconds, 0);
            _budgetBytes = Math.Min(_budgetBytes + (elapsed * BitsPerSecond / 8.0), cost);
            _lastRefill = now;
        }

        _paced[(int)packet.Class - 1].Enqueue((packet, now));
        _pacedBytes += cost;
    }

    /// <summary>The next step at a time; a packet it returns is taken off the queue.</summary>
    /// <param name="now">The time on the pacer's clock.</param>
    /// <returns>The step.</returns>
    public PacingStep Next(TimeSpan now)
    {
        if (_audio.TryDequeue(out PacedPacket audio))
        {
            _budgetBytes -= Cost(audio);
            return new PacingStep(audio, Wait: null);
        }

        foreach (Queue<(PacedPacket Packet, TimeSpan Enqueued)> queue in _paced)
        {
            if (!queue.TryPeek(out (PacedPacket Packet, TimeSpan Enqueued) next))
            {
                continue;
            }

            int cost = Cost(next.Packet);
            if (Gate is { } gate && !gate(cost))
            {
                return new PacingStep(Packet: null, _gateRecheck);
            }

            TimeSpan wait = WaitFor(cost, next.Enqueued, now);
            if (wait > TimeSpan.Zero)
            {
                return new PacingStep(Packet: null, wait);
            }

            _ = queue.Dequeue();
            _pacedBytes -= cost;
            _budgetBytes -= cost;
            return new PacingStep(next.Packet, Wait: null);
        }

        return new PacingStep(Packet: null, Wait: null);
    }

    /// <summary>Takes every queued packet, for returning their buffers.</summary>
    /// <returns>The packets.</returns>
    public IEnumerable<PacedPacket> Clear()
    {
        while (_audio.TryDequeue(out PacedPacket audio))
        {
            yield return audio;
        }

        foreach (Queue<(PacedPacket Packet, TimeSpan Enqueued)> queue in _paced)
        {
            while (queue.TryDequeue(out (PacedPacket Packet, TimeSpan) next))
            {
                yield return next.Packet;
            }
        }

        _pacedBytes = 0;
    }

    private int Cost(PacedPacket packet) => packet.Length + PacketOverhead;

    private TimeSpan WaitFor(int bytes, TimeSpan enqueued, TimeSpan now)
    {
        long rate = BitsPerSecond;
        if (rate <= 0)
        {
            return TimeSpan.Zero;
        }

        TimeSpan remaining = MaxQueueDelay - (now - enqueued);
        if (remaining <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        double bytesPerSecond = Math.Max(rate / 8.0, _pacedBytes / remaining.TotalSeconds);
        double elapsed = (now - _lastRefill).TotalSeconds;
        _lastRefill = now;
        _budgetBytes = Math.Min(
            _budgetBytes + (Math.Max(elapsed, 0) * bytesPerSecond),
            Math.Max(bytesPerSecond * _maxBurst.TotalSeconds, bytes)
        );
        double deficit = bytes - _budgetBytes;
        return deficit <= 0
            ? TimeSpan.Zero
            : TimeSpan.FromSeconds(Math.Max(deficit / bytesPerSecond, _burstInterval.TotalSeconds));
    }
}
