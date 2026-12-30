using System.Collections.Immutable;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>How audio and video leave the receiver.</summary>
public enum PlayoutMode
{
    /// <summary>Each frame goes to its sink as soon as it is decoded: the lowest latency, no lip sync.</summary>
    OnArrival,

    /// <summary>
    /// Audio and video are held in one adaptive buffer and released by capture time, so they lip-sync.
    /// </summary>
    Synced,
}
