using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>Which side of the negotiation a session takes.</summary>
public enum MediaSessionRole
{
    /// <summary>Makes the offer, and controls connectivity checks.</summary>
    Offerer,

    /// <summary>Waits for an offer and answers it.</summary>
    Answerer,
}
