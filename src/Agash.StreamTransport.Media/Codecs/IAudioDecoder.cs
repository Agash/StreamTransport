using System.Buffers;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>An audio decoder.</summary>
public interface IAudioDecoder : IDisposable
{
    /// <summary>The PCM format it produces.</summary>
    AudioFormat Output { get; }

    /// <summary>Decodes a packet.</summary>
    /// <param name="frame">The packet.</param>
    /// <param name="consumer">Where the audio goes.</param>
    void Decode(in EncodedAudioFrame frame, IAudioFrameConsumer consumer);

    /// <summary>Makes up audio for a lost packet (packet loss concealment).</summary>
    /// <param name="duration">How long the gap is.</param>
    /// <param name="timestamp">When the gap starts.</param>
    /// <param name="consumer">Where the audio goes.</param>
    void Conceal(TimeSpan duration, MediaTimestamp timestamp, IAudioFrameConsumer consumer);
}
