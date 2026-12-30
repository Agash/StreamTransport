using System.Buffers;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>
/// A video encoder. It takes the frames <see cref="VideoEncoderInfo.Input"/> allows as they are, and
/// hands access units to the consumer, possibly later than the frame that produced them.
/// </summary>
public interface IVideoEncoder : IDisposable
{
    /// <summary>What the encoder takes and can do.</summary>
    VideoEncoderInfo Info { get; }

    /// <summary>Encodes a frame.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="request">Whether it must be a keyframe.</param>
    /// <param name="consumer">Where access units go.</param>
    void Encode(in VideoFrame frame, in EncodeRequest request, IEncodedVideoConsumer consumer);

    /// <summary>Changes the rate target, as congestion control asks.</summary>
    /// <param name="target">The new target.</param>
    void Reconfigure(in RateTarget target);

    /// <summary>Hands out every access unit still inside the encoder.</summary>
    /// <param name="consumer">Where they go.</param>
    void Flush(IEncodedVideoConsumer consumer);
}
