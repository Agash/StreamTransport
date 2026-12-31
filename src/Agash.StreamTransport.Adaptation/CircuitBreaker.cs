using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Adaptation;

/// <summary>
/// The RTP circuit breakers of RFC 8083, kept apart from congestion control: the controller decides the rate;
/// this decides when sending is no longer safe or useful. One missed report does nothing, and intermittent
/// feedback loss is the controller's to absorb; three silent reporting intervals (a vanished receiver or
/// return path), reports that keep showing nothing arriving (a failed forward path), or a rate an order of
/// magnitude above what TCP would get (persistent congestion) trip it. Congestion first reduces media to a
/// tenth; if that does not resolve it within the next window, transmission ceases. Once open, it stays open
/// until <see cref="TryReset"/>, which refuses before the triggering interval has passed (section 4.5).
/// </summary>
/// <param name="options">The tunables; RFC 8083's defaults when null.</param>
/// <remarks>Not thread-safe: the transport feeds it from one place.</remarks>
public sealed class CircuitBreaker(CircuitBreakerOptions? options = null)
{
    private readonly CircuitBreakerOptions _options = options ?? new CircuitBreakerOptions();

    // The last CB_INTERVAL reports about the stream.
    private readonly Queue<Report> _reports = new();

    // Reports since the window last started over, those that have left it included.
    private long _reportsCounted;
    private TimeSpan? _lastFeedback;
    private TimeSpan? _lastSent;
    private TimeSpan _lastReport;
    private uint _highestReported;
    private bool _haveHighest;
    private int _stalledReports;
    private TimeSpan _trippedAt;
    private TimeSpan _triggeringInterval;
    private TimeSpan _reducedAt;

    /// <summary>Gets the current state.</summary>
    public CircuitBreakerState State { get; private set; }

    /// <summary>Gets why it last tripped.</summary>
    public CircuitBreakerReason Reason { get; private set; }

    /// <summary>
    /// Gets the cap on the media rate while <see cref="CircuitBreakerState.Reduced"/>: a tenth of the rate that
    /// tripped it; zero otherwise.
    /// </summary>
    public long ReducedBitsPerSecond { get; private set; }

    /// <summary>
    /// Gets when <see cref="TryReset"/> closes an open breaker: once as long as it took to trip has passed again.
    /// </summary>
    public TimeSpan ResumableAt => _trippedAt + _triggeringInterval;

    /// <summary>Notes that media went out.</summary>
    /// <param name="now">Now, on the sender's monotonic clock.</param>
    public void OnSent(TimeSpan now)
    {
        _lastSent = now;
        _lastFeedback ??= now;
    }

    /// <summary>Notes that feedback about this sender arrived, of any kind (reduced-size included).</summary>
    /// <param name="now">Now, on the sender's monotonic clock.</param>
    public void OnFeedback(TimeSpan now) => _lastFeedback = now;

    /// <summary>
    /// Folds in a reception report about this sender's media: how far it got and what fraction was lost in
    /// the interval it covers.
    /// </summary>
    /// <param name="now">Now, on the sender's monotonic clock.</param>
    /// <param name="extendedHighestSequence">The highest sequence number the receiver had, extended.</param>
    /// <param name="fractionLost">The loss over the report's interval, 0 to 1.</param>
    /// <param name="roundTrip">The round trip.</param>
    /// <param name="sendBitsPerSecond">The rate the stream was sent at since its previous report; zero when idle.</param>
    /// <param name="packetSize">The mean packet size, in bytes.</param>
    public void OnReceptionReport(
        TimeSpan now,
        uint extendedHighestSequence,
        double fractionLost,
        TimeSpan roundTrip,
        long sendBitsPerSecond,
        int packetSize
    )
    {
        _lastFeedback = now;
        if (State == CircuitBreakerState.Open)
        {
            return;
        }

        // Both checks apply only to a stream that is sending (sections 4.2 and 4.3): an idle stream's
        // reports cannot show progress.
        if (sendBitsPerSecond <= 0)
        {
            _lastReport = now;
            return;
        }

        // Media timeout (section 4.2): reports that keep showing no progress while media is sent.
        bool progressed = !_haveHighest || (int)(extendedHighestSequence - _highestReported) > 0;
        _highestReported = extendedHighestSequence;
        _haveHighest = true;
        _stalledReports = progressed ? 0 : _stalledReports + 1;
        if (_stalledReports >= MediaTimeoutReports(roundTrip))
        {
            Trip(
                now,
                CircuitBreakerReason.MediaTimeout,
                _options.ReceiverReportInterval * _stalledReports
            );
            return;
        }

        // Congestion (section 4.3): what a TCP flow would get at the loss and round trip of the last CB_INTERVAL
        // reports, against the rate sent. All three are averages over those reports: a report's round trip is
        // a single sample, and one taken while a wireless link stalls says nothing about the other reports'
        // loss, nor about the "reasonable timescale" the section compares on.
        TimeSpan interval =
            _lastReport == TimeSpan.Zero ? _options.ReceiverReportInterval : now - _lastReport;
        _lastReport = now;
        if (roundTrip <= TimeSpan.Zero || packetSize <= 0)
        {
            return;
        }

        int window = CongestionWindowReports(roundTrip);
        _reports.Enqueue(
            new Report(
                Math.Clamp(fractionLost, 0, 1),
                roundTrip.TotalSeconds,
                sendBitsPerSecond,
                interval.TotalSeconds
            )
        );
        _reportsCounted++;
        while (_reports.Count > window)
        {
            _ = _reports.Dequeue();
        }

        // Evaluated once more than CB_INTERVAL reports have come.
        if (_reportsCounted <= window)
        {
            return;
        }

        (double lost, double averageRoundTrip, double averageRate, double total) = Average();
        double tcpBitsPerSecond = TcpThroughput(packetSize, averageRoundTrip, lost) * 8;
        var windowSpan = TimeSpan.FromSeconds(total);
        if (averageRate <= 10 * tcpBitsPerSecond)
        {
            // Resolved: a reduction that held for a full window is lifted.
            if (State == CircuitBreakerState.Reduced && now - _reducedAt >= windowSpan)
            {
                State = CircuitBreakerState.Closed;
                Reason = CircuitBreakerReason.None;
                ReducedBitsPerSecond = 0;
            }

            return;
        }

        if (State == CircuitBreakerState.Reduced && now - _reducedAt >= windowSpan)
        {
            Trip(now, CircuitBreakerReason.Congestion, windowSpan);
        }
        else if (State == CircuitBreakerState.Closed)
        {
            State = CircuitBreakerState.Reduced;
            Reason = CircuitBreakerReason.Congestion;
            ReducedBitsPerSecond = Math.Max(1, (long)(averageRate / 10));
            _reducedAt = now;
            StartWindowOver();
        }
    }

    /// <summary>Checks the feedback timeout as time passes.</summary>
    /// <param name="now">Now, on the sender's monotonic clock.</param>
    /// <returns>The state.</returns>
    public CircuitBreakerState OnTick(TimeSpan now)
    {
        // RTCP timeout (section 4.1): sending, and nothing back for three deterministic intervals.
        TimeSpan timeout = _options.ReportingInterval * 3;
        if (
            State != CircuitBreakerState.Open
            && _lastSent is { } sent
            && _lastFeedback is { } heard
            && now - sent < timeout
            && now - heard >= timeout
        )
        {
            Trip(now, CircuitBreakerReason.FeedbackTimeout, now - heard);
        }

        return State;
    }

    /// <summary>
    /// Closes an open breaker so media can flow again, when the application has reason to think the problem
    /// has passed (a user's decision, a new network). Refused until the time it took to trip has passed again.
    /// </summary>
    /// <param name="now">Now, on the sender's monotonic clock.</param>
    /// <returns>Whether it closed.</returns>
    public bool TryReset(TimeSpan now)
    {
        if (State == CircuitBreakerState.Open && now < ResumableAt)
        {
            return false;
        }

        State = CircuitBreakerState.Closed;
        Reason = CircuitBreakerReason.None;
        ReducedBitsPerSecond = 0;
        _stalledReports = 0;
        _haveHighest = false;
        StartWindowOver();
        _lastFeedback = now;
        return true;
    }

    private void StartWindowOver()
    {
        _reports.Clear();
        _reportsCounted = 0;
    }

    // The averages over the window, each report weighted by the time it covers.
    private Report Average()
    {
        double lost = 0;
        double roundTrip = 0;
        double rate = 0;
        double total = 0;
        foreach (Report report in _reports)
        {
            lost += report.FractionLost * report.Seconds;
            roundTrip += report.RoundTrip * report.Seconds;
            rate += report.BitsPerSecond * report.Seconds;
            total += report.Seconds;
        }

        return total > 0
            ? new Report(lost / total, roundTrip / total, rate / total, total)
            : default;
    }

    private void Trip(TimeSpan now, CircuitBreakerReason reason, TimeSpan triggeringInterval)
    {
        State = CircuitBreakerState.Open;
        Reason = reason;
        ReducedBitsPerSecond = 0;
        _trippedAt = now;
        _triggeringInterval = triggeringInterval;
    }

    // MEDIA_TIMEOUT = ceil(k * max(Tf, Tr, Tdr) / Tdr); frames come far faster than reports here.
    private int MediaTimeoutReports(TimeSpan roundTrip)
    {
        double tdr = _options.ReceiverReportInterval.TotalSeconds;
        return (int)
            Math.Ceiling(
                _options.MediaTimeoutReports * Math.Max(roundTrip.TotalSeconds, tdr) / tdr
            );
    }

    // CB_INTERVAL = ceil(3 * min(max(10 G Tf, 10 Tr, 3 Tdr), max(15, 3 Td)) / (3 Tdr)).
    private int CongestionWindowReports(TimeSpan roundTrip)
    {
        double tdr = _options.ReceiverReportInterval.TotalSeconds;
        double td = _options.ReportingInterval.TotalSeconds;
        double span = Math.Min(
            Math.Max(
                Math.Max(10 * _options.GroupOfPictures.TotalSeconds, 10 * roundTrip.TotalSeconds),
                3 * tdr
            ),
            Math.Max(15, 3 * td)
        );
        return Math.Max(1, (int)Math.Ceiling(3 * span / (3 * tdr)));
    }

    // TCP Reno throughput in bytes per second (Padhye, as in RFC 5348; b = 1, t_RTO = 4 Tr), or the
    // simplified form RFC 8083 recommends.
    private double TcpThroughput(int packetSize, double roundTrip, double p)
    {
        if (p <= 0)
        {
            return double.PositiveInfinity;
        }

        double denominator = roundTrip * Math.Sqrt(2 * p / 3);
        if (_options.FullThroughputEquation)
        {
            denominator += 4 * roundTrip * (3 * Math.Sqrt(3 * p / 8)) * p * (1 + (32 * p * p));
        }

        return packetSize / denominator;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Report(
        double FractionLost,
        double RoundTrip,
        double BitsPerSecond,
        double Seconds
    );
}
