using System.Collections.Immutable;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>
/// A use-case preset for <see cref="MediaSessionOptions"/>. The workloads have opposing needs, so the
/// profile is the one knob a host sets; it expands into codec preference, rate control tuning, loss
/// repair and playout.
/// </summary>
public enum MediaProfile
{
    /// <summary>
    /// Two-way sharing over a LAN or a good link: latency first, low loss. Broadly decodable codecs first,
    /// playout on arrival, retransmission for repair.
    /// </summary>
    InteractiveP2P,

    /// <summary>Desktop or screen with audio: sharp text and edges on a stable link.</summary>
    ScreenShare,

    /// <summary>
    /// One-way field contribution over cellular: lossy, variable and high-RTT. Forward error correction,
    /// a deep adaptive playout buffer, and lip-synced playout.
    /// </summary>
    IrlContribution,

    /// <summary>
    /// An avatar with transparency: alpha in the codec's own alpha layer where both peers code it, and
    /// otherwise colour and alpha packed side by side through an opaque codec and recomposited on the
    /// receiver.
    /// </summary>
    AvatarTransparent,
}
