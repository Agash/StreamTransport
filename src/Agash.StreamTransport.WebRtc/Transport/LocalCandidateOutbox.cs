using WebRtcIceCandidate = Agash.StreamTransport.WebRtc.Ice.IceCandidate;

namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>
/// Holds local candidates back while a description that starts an ICE session is on its way. A peer that gets a
/// candidate before the description it belongs to has no session for it, or takes it for the one before a restart;
/// candidates are trickled after the description is conveyed (RFC 8838 section 9), in the order they
/// were gathered (section 17).
/// </summary>
/// <param name="send">Starts sending one candidate to the peer; it does not wait.</param>
internal sealed class LocalCandidateOutbox(Action<WebRtcIceCandidate> send)
{
    private readonly Lock _gate = new();
    private readonly List<WebRtcIceCandidate> _held = [];
    private bool _holding = true;

    /// <summary>Holds candidates from here on, before the description that starts a session is made.</summary>
    public void Hold()
    {
        lock (_gate)
        {
            _holding = true;
        }
    }

    /// <summary>Forgets the held candidates, which the description is about to carry.</summary>
    public void Described()
    {
        lock (_gate)
        {
            _held.Clear();
        }
    }

    /// <summary>Sends the held candidates, now that the description is sent, and later ones at once.</summary>
    public void Release()
    {
        lock (_gate)
        {
            _holding = false;
            WebRtcIceCandidate[] held = [.. _held];
            _held.Clear();
            foreach (WebRtcIceCandidate candidate in held)
            {
                send(candidate);
            }
        }
    }

    /// <summary>Sends a candidate, or holds it.</summary>
    /// <param name="candidate">The candidate.</param>
    public void Add(WebRtcIceCandidate candidate)
    {
        lock (_gate)
        {
            if (_holding)
            {
                _held.Add(candidate);
            }
            else
            {
                send(candidate);
            }
        }
    }
}
