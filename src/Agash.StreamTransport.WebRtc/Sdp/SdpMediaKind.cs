using System.Collections.Immutable;
using Dtls.Core;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>The kind of media in an <c>m=</c> section.</summary>
public enum SdpMediaKind
{
    /// <summary>Audio.</summary>
    Audio,

    /// <summary>Video.</summary>
    Video,

    /// <summary>A data channel (application).</summary>
    Application,
}
