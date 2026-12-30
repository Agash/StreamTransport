using System.Buffers;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>What an encoder's rate control and latency settings are chosen for.</summary>
public enum EncodeTuning
{
    /// <summary>Lowest delay: a shallow rate-control buffer and no lookahead or reordering.</summary>
    Interactive,

    /// <summary>Screen content: sharper text and more bits per picture, at a little more delay.</summary>
    ScreenContent,

    /// <summary>A lossy, varying uplink: a deeper rate-control buffer that rides out rate swings.</summary>
    LossResilient,
}
