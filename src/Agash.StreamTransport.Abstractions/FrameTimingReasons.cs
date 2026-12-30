using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>Why a video frame carries timing: on a schedule, for its size, or both.</summary>
[Flags]
public enum FrameTimingReasons : byte
{
    /// <summary>Not a timing frame.</summary>
    None = 0,

    /// <summary>Chosen by the periodic timer, every 200 ms of capture time.</summary>
    Timer = 1,

    /// <summary>Chosen because it is five times the average frame or more.</summary>
    Size = 2,
}
