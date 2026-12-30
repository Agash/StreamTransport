using System.Collections.Immutable;
using Dtls.Core;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>The direction of a media section (RFC 8866 §6.7).</summary>
public enum SdpDirection
{
    /// <summary>Send and receive.</summary>
    SendRecv,

    /// <summary>Send only.</summary>
    SendOnly,

    /// <summary>Receive only.</summary>
    RecvOnly,

    /// <summary>Neither send nor receive.</summary>
    Inactive,
}
