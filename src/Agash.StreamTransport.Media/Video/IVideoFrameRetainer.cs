using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>Keeps frames past the call that delivered them, in the producer's own way.</summary>
public interface IVideoFrameRetainer
{
    /// <summary>Keeps a frame this producer delivered.</summary>
    /// <param name="frame">The frame.</param>
    /// <returns>An owning lease.</returns>
    VideoFrameLease Retain(in VideoFrame frame);
}
