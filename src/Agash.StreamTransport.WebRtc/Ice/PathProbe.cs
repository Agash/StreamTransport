namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>
/// Finds out in a few round trips whether the path media goes over still answers, once something raised the doubt: it
/// went quiet, or the peer named a new address, which it does when it loses the one before.
/// </summary>
/// <remarks>
/// libwebrtc waits for its receiving timeout and then a second against flapping before it leaves a path. Checks sent
/// close together (RFC 8445 section 6.1.4.2 allows one every Ta) that all stay without an answer settle it sooner, and a
/// path that works ends the doubt with its answer. They are connectivity checks: consent keeps the pace of RFC 7675
/// section 5.1.
/// </remarks>
internal sealed class PathProbe
{
    private const int LeastChecks = 3;
    private static readonly TimeSpan _leastPatience = TimeSpan.FromMilliseconds(200);

    private int _checks;

    /// <summary>Gets when the doubt arose; null while there is none.</summary>
    public TimeSpan? Since { get; private set; }

    /// <summary>How long a path may leave the checks without an answer: four round trips, at least 200 ms.</summary>
    /// <param name="roundTrip">The path's round trip.</param>
    /// <param name="most">The longest.</param>
    /// <returns>The time.</returns>
    public static TimeSpan Patience(TimeSpan? roundTrip, TimeSpan most)
    {
        TimeSpan wanted = (roundTrip ?? TimeSpan.Zero) * 4;
        return TimeSpan.FromTicks(
            Math.Min(most.Ticks, Math.Max(wanted.Ticks, _leastPatience.Ticks))
        );
    }

    /// <summary>Raises the doubt, unless it is there already.</summary>
    /// <param name="now">The time.</param>
    public void Start(TimeSpan now) => Since ??= now;

    /// <summary>Ends it.</summary>
    public void Stop()
    {
        Since = null;
        _checks = 0;
    }

    /// <summary>Whether the next check is to be sent, which counts it.</summary>
    /// <param name="patience">How long the path has to answer.</param>
    /// <param name="now">The time.</param>
    /// <returns>Whether to send one.</returns>
    public bool TryNext(TimeSpan patience, TimeSpan now)
    {
        if (Since is not { } since || now - since < patience / (LeastChecks + 1) * _checks)
        {
            return false;
        }

        _checks++;
        return true;
    }

    /// <summary>Whether the checks stayed without an answer for long enough.</summary>
    /// <param name="patience">How long the path has to answer.</param>
    /// <param name="now">The time.</param>
    /// <returns>Whether the path is gone.</returns>
    public bool IsGone(TimeSpan patience, TimeSpan now) =>
        Since is { } since && _checks >= LeastChecks && now - since >= patience;
}
