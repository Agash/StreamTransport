using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>
/// A decoder that rebuilds a lost packet from redundancy in the packet after it, such as Opus in-band
/// forward error correction. Receivers use it in place of concealment when the next packet is at hand.
/// </summary>
public interface IAudioLossRecovery
{
    /// <summary>
    /// Delivers the audio of a lost packet rebuilt from the packet after it, or concealed when that
    /// packet carries no redundancy. Decode <paramref name="next"/> itself afterwards as usual.
    /// </summary>
    /// <param name="next">The packet that arrived after the lost one.</param>
    /// <param name="lostDuration">How long the lost packet was.</param>
    /// <param name="lostTimestamp">When the lost packet started.</param>
    /// <param name="consumer">Where the audio goes.</param>
    void Recover(
        in EncodedAudioFrame next,
        TimeSpan lostDuration,
        MediaTimestamp lostTimestamp,
        IAudioFrameConsumer consumer
    );
}
