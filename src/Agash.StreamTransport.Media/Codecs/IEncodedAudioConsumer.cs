using System.Buffers;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>Receives encoded audio.</summary>
public interface IEncodedAudioConsumer
{
    /// <summary>A packet; valid only during the call.</summary>
    /// <param name="frame">The packet.</param>
    void OnEncoded(in EncodedAudioFrame frame);
}
