using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>Receives audio from a source on the source's thread.</summary>
public interface IAudioFrameConsumer
{
    /// <summary>Audio; valid only during the call.</summary>
    /// <param name="frame">The frame.</param>
    void OnFrame(in AudioFrame frame);
}
