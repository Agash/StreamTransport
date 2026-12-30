using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>Receives frames from a source on the source's thread.</summary>
public interface IVideoFrameConsumer
{
    /// <summary>
    /// A frame. It is valid only during the call: a consumer finishes with it, or calls
    /// <see cref="VideoFrame.Retain"/>, before returning.
    /// </summary>
    /// <param name="frame">The frame.</param>
    void OnFrame(in VideoFrame frame);
}
