using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>
/// The session descriptions a transport negotiates with, read by the transport's own parser so that
/// signaling which has to judge a description (a WHEP counter-offer, a description arriving out of band)
/// judges it exactly as the session will.
/// </summary>
public interface ISessionDescriptionFormat
{
    /// <summary>The media type descriptions travel as, such as <c>application/sdp</c>.</summary>
    string MediaType { get; }

    /// <summary>
    /// Whether the text is a description of the kind given that this transport can negotiate with: it
    /// parses, and carries what an offer or an answer of the transport's protocol must.
    /// </summary>
    /// <param name="description">The description.</param>
    /// <returns>Whether the session can take it.</returns>
    bool IsValid(SessionDescription description);
}
