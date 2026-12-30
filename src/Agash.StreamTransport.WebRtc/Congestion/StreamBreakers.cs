using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Congestion;

/// <summary>
/// RFC 8083 circuit breakers, one per stream this side sends: reports about any of its streams, or reduced-size
/// RTCP, count as feedback, and the reception blocks about each stream feed its media-timeout and congestion
/// checks. When any opens, media on the connection stops (section 4.5: the 5-tuple ceases) until the application
/// resumes it; while one is reduced, the capacity is capped at a tenth of the rate that tripped it. A breaker
/// opened by a path failure (media or feedback timeout) resumes on its own once ICE shows the path carries packets
/// both ways again, an answered consent check or a new pair: section 4.5 allows a restart on information that the
/// problem has passed, no sooner than the time it took to trip.
/// </summary>
/// <param name="options">The breakers' limits; the defaults when null.</param>
/// <param name="clock">The connection's clock.</param>
/// <param name="ice">The path, whose confirmations resume media.</param>
/// <param name="logger">Logging.</param>
internal sealed partial class StreamBreakers(
    CircuitBreakerOptions? options,
    ConnectionClock clock,
    IceSession ice,
    ILogger logger
)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<uint, StreamBreaker> _breakers = [];
    private int _state;

    // Why the breaker opened, and the ICE path confirmations then.
    private CircuitBreakerReason _openReason;
    private long _confirmationsAtOpen;

    /// <summary>Raised when the connection's state changes, with the reason.</summary>
    public event EventHandler<CircuitBreakerChange>? Changed;

    /// <summary>Gets the connection's state, the worst of its streams'.</summary>
    public CircuitBreakerState State => (CircuitBreakerState)Volatile.Read(ref _state);

    /// <summary>Resumes media after a breaker opened, once as long as it took to trip has passed again.</summary>
    /// <returns>Whether media flows again.</returns>
    public bool TryResume()
    {
        TimeSpan now = clock.Now;
        lock (_gate)
        {
            foreach (StreamBreaker stream in _breakers.Values)
            {
                if (!stream.Breaker.TryReset(now))
                {
                    return false;
                }
            }
        }

        Update(CircuitBreakerReason.None);
        return true;
    }

    /// <summary>Notes a sent packet.</summary>
    /// <param name="ssrc">Its stream, as it goes out.</param>
    /// <param name="bytes">Its size.</param>
    public void OnSent(uint ssrc, int bytes)
    {
        TimeSpan now = clock.Now;
        lock (_gate)
        {
            if (!_breakers.TryGetValue(ssrc, out StreamBreaker? stream))
            {
                stream = new StreamBreaker(new CircuitBreaker(options), now);
                _breakers[ssrc] = stream;
            }

            stream.Breaker.OnSent(now);
            stream.Bytes += bytes;
            stream.Packets++;
        }
    }

    /// <summary>Notes RTCP that shows the peer still reports.</summary>
    public void OnFeedback()
    {
        TimeSpan now = clock.Now;
        lock (_gate)
        {
            foreach (StreamBreaker stream in _breakers.Values)
            {
                stream.Breaker.OnFeedback(now);
            }
        }
    }

    /// <summary>Takes a reception block about one of this side's streams.</summary>
    /// <param name="ssrc">The stream, as it goes out.</param>
    /// <param name="extendedHighest">The block's extended highest sequence number.</param>
    /// <param name="fractionLost">The block's fraction lost, in 1/256.</param>
    /// <param name="roundTrip">The round trip.</param>
    public void OnReport(uint ssrc, uint extendedHighest, byte fractionLost, TimeSpan roundTrip)
    {
        TimeSpan now = clock.Now;
        CircuitBreakerReason reason;
        lock (_gate)
        {
            if (!_breakers.TryGetValue(ssrc, out StreamBreaker? stream))
            {
                return;
            }

            // The rate and mean packet size since this stream's previous report.
            double seconds = (now - stream.Since).TotalSeconds;
            long rate = seconds > 0 ? (long)(stream.Bytes * 8 / seconds) : 0;
            int packetSize = stream.Packets > 0 ? (int)(stream.Bytes / stream.Packets) : 0;
            stream.Bytes = 0;
            stream.Packets = 0;
            stream.Since = now;
            stream.Breaker.OnReceptionReport(
                now,
                extendedHighest,
                fractionLost / 256.0,
                roundTrip,
                rate,
                packetSize
            );
            reason = stream.Breaker.Reason;
        }

        Update(reason);
    }

    /// <summary>The breakers' timeouts, and resuming once the path is confirmed.</summary>
    public void OnTick()
    {
        TimeSpan now = clock.Now;
        CircuitBreakerReason reason = CircuitBreakerReason.None;
        lock (_gate)
        {
            foreach (StreamBreaker stream in _breakers.Values)
            {
                if (stream.Breaker.OnTick(now) != CircuitBreakerState.Closed)
                {
                    reason = stream.Breaker.Reason;
                }
            }
        }

        Update(reason);
        ResumeIfPathConfirmed();
    }

    /// <summary>Forgets a stream that left its SSRC: nothing is sent or reported on it.</summary>
    /// <param name="ssrc">The SSRC.</param>
    public void Forget(uint ssrc)
    {
        lock (_gate)
        {
            _ = _breakers.Remove(ssrc);
        }
    }

    /// <summary>Holds an estimate to the breaker's cap while one is reduced.</summary>
    /// <param name="estimate">The estimate.</param>
    /// <returns>The estimate within the cap.</returns>
    public CapacityEstimate Cap(CapacityEstimate estimate)
    {
        if (State != CircuitBreakerState.Reduced)
        {
            return estimate;
        }

        long cap = long.MaxValue;
        lock (_gate)
        {
            foreach (StreamBreaker stream in _breakers.Values)
            {
                if (stream.Breaker.ReducedBitsPerSecond > 0)
                {
                    cap = Math.Min(cap, stream.Breaker.ReducedBitsPerSecond);
                }
            }
        }

        return SendLimits.Within(estimate, cap);
    }

    [LoggerMessage(
        EventId = 1159,
        Level = LogLevel.Warning,
        Message = "Circuit breaker {State}: {Reason}"
    )]
    private static partial void LogState(
        ILogger logger,
        CircuitBreakerState state,
        CircuitBreakerReason reason
    );

    [LoggerMessage(
        EventId = 1179,
        Level = LogLevel.Information,
        Message = "Media resumed: ICE shows the path carries packets both ways again"
    )]
    private static partial void LogResumedOnPath(ILogger logger);

    private void ResumeIfPathConfirmed()
    {
        lock (_gate)
        {
            if (
                State != CircuitBreakerState.Open
                || _openReason
                    is not (
                        CircuitBreakerReason.MediaTimeout
                        or CircuitBreakerReason.FeedbackTimeout
                    )
                || ice.Agent is not { } agent
                || agent.PathConfirmations <= _confirmationsAtOpen
            )
            {
                return;
            }
        }

        if (TryResume())
        {
            LogResumedOnPath(logger);
        }
    }

    // The connection takes its streams' worst state.
    private void Update(CircuitBreakerReason reason)
    {
        CircuitBreakerState state = CircuitBreakerState.Closed;
        lock (_gate)
        {
            foreach (StreamBreaker stream in _breakers.Values)
            {
                if (stream.Breaker.State > state)
                {
                    state = stream.Breaker.State;
                    reason = stream.Breaker.Reason;
                }
            }

            if (state == State)
            {
                return;
            }

            Volatile.Write(ref _state, (int)state);
            if (state == CircuitBreakerState.Open)
            {
                _openReason = reason;
                _confirmationsAtOpen = ice.Agent?.PathConfirmations ?? 0;
            }
        }

        LogState(logger, state, reason);
        Changed?.Invoke(this, new CircuitBreakerChange(state, reason));
    }

    // A stream's breaker, and what the stream sent since its last reception block.
    private sealed class StreamBreaker(CircuitBreaker breaker, TimeSpan since)
    {
        public CircuitBreaker Breaker { get; } = breaker;

        public TimeSpan Since { get; set; } = since;

        public long Bytes { get; set; }

        public long Packets { get; set; }
    }
}
