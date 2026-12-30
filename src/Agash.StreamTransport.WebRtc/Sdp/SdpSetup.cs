using System.Collections.Immutable;
using Dtls.Core;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>
/// The DTLS role advertised by <c>a=setup</c> (RFC 4145, RFC 8842 section 5.1). <c>holdconn</c> is not a
/// value here: DTLS never uses it.
/// </summary>
public enum SdpSetup
{
    /// <summary>actpass - offer the choice (offers).</summary>
    ActPass,

    /// <summary>active - be the DTLS client.</summary>
    Active,

    /// <summary>passive - be the DTLS server.</summary>
    Passive,
}
