namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// Tells a decoder that has stopped giving pictures from one that holds a few back: FFmpeg skips a frame it cannot
/// decode and reports success, so only the missing picture shows it.
/// </summary>
internal sealed class DecodeProgress
{
    // Frames a decoder may swallow beyond those it held back at its last picture.
    private const int Tolerated = 2;

    // Before the first picture nothing is known of how many a decoder holds back; hardware ones fill a pipeline.
    private const int Opening = 16;

    private readonly Queue<long> _inside = new();
    private int _allowed = Opening;

    /// <summary>Notes a frame going in.</summary>
    /// <param name="pts">Its pts.</param>
    public void OnGiven(long pts) => _inside.Enqueue(pts);

    /// <summary>Notes a picture coming out: every frame up to it has been dealt with.</summary>
    /// <param name="pts">Its pts.</param>
    public void OnPicture(long pts)
    {
        while (_inside.TryPeek(out long oldest) && oldest <= pts)
        {
            _ = _inside.Dequeue();
        }

        _allowed = _inside.Count + Tolerated;
    }

    /// <summary>Whether more frames went in without a picture than the decoder holds back. It counts anew after saying so.</summary>
    /// <returns>Whether the decoder has stalled.</returns>
    public bool HasStalled()
    {
        if (_inside.Count <= _allowed)
        {
            return false;
        }

        _inside.Clear();
        return true;
    }
}
