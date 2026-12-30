using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>
/// A source of video frames: a capture, a decoder, a shared texture. Sources push: they call their
/// consumer as frames are made, on their own thread, and never wait to be polled.
/// </summary>
public interface IVideoSource
{
    /// <summary>
    /// Starts delivering frames that meet the constraints, as closely as the source can, to a consumer.
    /// </summary>
    /// <param name="consumer">Where frames go.</param>
    /// <param name="constraints">What the consumer accepts.</param>
    /// <returns>
    /// A handle that stops delivery when disposed: once that returns the consumer is called no more, except by the
    /// call it may be disposing it in.
    /// </returns>
    IDisposable Connect(IVideoFrameConsumer consumer, VideoConstraints constraints);
}
