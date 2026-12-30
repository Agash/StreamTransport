using System.Buffers;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>Receives encoded video on the encoder's thread.</summary>
public interface IEncodedVideoConsumer
{
    /// <summary>An access unit; valid only during the call.</summary>
    /// <param name="frame">The access unit.</param>
    void OnEncoded(in EncodedVideoFrame frame);
}
