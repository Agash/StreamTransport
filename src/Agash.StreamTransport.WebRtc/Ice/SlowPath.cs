namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>
/// Finds out whether the path media goes over still answers, but far more slowly than another one: a modem that lost its
/// coverage and hangs on at a fraction of its rate. Priorities alone would keep media on it.
/// </summary>
/// <remarks>
/// What the controlling agent picks a pair by is its own matter (RFC 8445 section 8.1.1). One slow answer may be a burst of traffic, so the path is asked again in quick succession, and only answers
/// that are all slow count.
/// </remarks>
internal sealed class SlowPath
{
    private const int AnswersToBeSure = 5;
    private static readonly TimeSpan _leastDifference = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan _interval = TimeSpan.FromMilliseconds(200);

    private int _slowAnswers;

    /// <summary>Whether a round trip is so much longer than another that media is better off there.</summary>
    /// <param name="roundTrip">The round trip.</param>
    /// <param name="other">The other path's.</param>
    /// <returns>Whether it is three times as long, and by 200 ms at least.</returns>
    public static bool IsFarSlower(TimeSpan roundTrip, TimeSpan other) =>
        roundTrip >= other * 3 && roundTrip - other >= _leastDifference;

    /// <summary>Forgets the answers so far.</summary>
    public void Reset() => _slowAnswers = 0;

    /// <summary>Notes an answer to a check of the path.</summary>
    /// <param name="roundTrip">Its round trip.</param>
    /// <param name="quickest">The round trip of the quickest other path, if there is one.</param>
    /// <returns>Whether the path is slow for certain, which starts the count over.</returns>
    public bool Note(TimeSpan roundTrip, TimeSpan? quickest)
    {
        if (quickest is not { } other || !IsFarSlower(roundTrip, other))
        {
            _slowAnswers = 0;
            return false;
        }

        _slowAnswers++;
        if (_slowAnswers < AnswersToBeSure)
        {
            return false;
        }

        _slowAnswers = 0;
        return true;
    }

    /// <summary>Whether the path is to be asked again now rather than when its next check is due.</summary>
    /// <param name="sinceLastCheck">How long ago its last check was sent.</param>
    /// <returns>Whether to send one.</returns>
    public bool WantsCheck(TimeSpan sinceLastCheck) =>
        _slowAnswers > 0 && sinceLastCheck >= _interval;
}
