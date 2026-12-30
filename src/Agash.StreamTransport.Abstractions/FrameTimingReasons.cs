using System.Diagnostics.CodeAnalysis;

namespace Agash.StreamTransport;

/// <summary>Why a video frame carries timing: on a schedule, for its size, or both.</summary>
[Flags]
[SuppressMessage(
    "Design",
    "CA1028",
    Justification = "The value is the number the protocol puts on the wire, in its width."
)]
public enum FrameTimingReasons : byte
{
    /// <summary>Not a timing frame.</summary>
    None = 0,

    /// <summary>Chosen by the periodic timer, every 200 ms of capture time.</summary>
    Timer = 1,

    /// <summary>Chosen because it is five times the average frame or more.</summary>
    Size = 1 << 1,
}
