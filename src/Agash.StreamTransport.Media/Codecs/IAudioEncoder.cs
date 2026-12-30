using System.Buffers;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>An audio encoder.</summary>
public interface IAudioEncoder : IDisposable
{
    /// <summary>The PCM format it takes.</summary>
    AudioFormat Input { get; }

    /// <summary>Encodes audio; packets go to the consumer as whole codec frames fill.</summary>
    /// <param name="frame">The audio.</param>
    /// <param name="consumer">Where packets go.</param>
    void Encode(in AudioFrame frame, IEncodedAudioConsumer consumer);

    /// <summary>Changes the target bit rate.</summary>
    /// <param name="bitsPerSecond">The new target.</param>
    void Reconfigure(int bitsPerSecond);
}
