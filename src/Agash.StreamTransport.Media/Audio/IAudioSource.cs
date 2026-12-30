using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>A source of audio that pushes frames to its consumer as they are made.</summary>
public interface IAudioSource
{
    /// <summary>The format the source produces.</summary>
    AudioFormat Format { get; }

    /// <summary>Starts delivering frames to a consumer.</summary>
    /// <param name="consumer">Where frames go.</param>
    /// <returns>
    /// A handle that stops delivery when disposed: once that returns the consumer is called no more, except by the
    /// call it may be disposing it in.
    /// </returns>
    IDisposable Connect(IAudioFrameConsumer consumer);
}
