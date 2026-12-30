using System.Buffers;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>What a new rate costs an encoder that is running.</summary>
public enum RateChange
{
    /// <summary>It is reopened: its start-up, and a keyframe.</summary>
    Reopen,

    /// <summary>
    /// It takes the rate in place but starts again with a keyframe, as an encoder that resets itself for
    /// a new rate does.
    /// </summary>
    Keyframe,

    /// <summary>It takes the rate in place and keeps coding the same stream.</summary>
    InPlace,
}
