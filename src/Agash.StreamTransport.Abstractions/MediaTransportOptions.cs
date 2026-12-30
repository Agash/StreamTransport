using System.Collections.Immutable;

namespace Agash.StreamTransport;

/// <summary>
/// Per-session settings of a transport. A transport derives its own record from this for what only it
/// knows; <c>with</c> keeps the derived type, so a room can set the servers on any transport's options.
/// </summary>
public record MediaTransportOptions
{
    /// <summary>
    /// Gets or initializes the connectivity servers: <c>stun:</c> URLs, and <c>turn:</c>/<c>turns:</c> URLs with their
    /// credentials. A room's servers are used when this is empty.
    /// </summary>
    public ImmutableArray<IceServer> IceServers { get; init; } = [];

    /// <summary>
    /// Gets or initializes a value indicating whether sent video is protected with forward error correction, which repairs loss without a
    /// retransmission round trip at the cost of repair traffic inside the same budget.
    /// </summary>
    public bool ForwardErrorCorrection { get; init; }

    /// <summary>
    /// Gets or initializes a value indicating whether repairs (retransmissions, FEC) travel over a second path on another interface when one is
    /// up, so a loss burst on one link is repaired over the other: a field device with two modems.
    /// </summary>
    public bool RepairOverSecondPath { get; init; }

    /// <summary>
    /// Gets or initializes how long the active path may stay silent before media moves to another one that is up, and so how
    /// fresh a standby path is kept; null for the transport's default. A field device on cellular links
    /// wants it short, since a silent modem rarely recovers in time to matter.
    /// </summary>
    public TimeSpan? PathFailover { get; init; }

    /// <summary>
    /// Gets or initializes the playout delay range this side asks the receiver to keep its video in; null asks nothing. Zero
    /// for both makes a browser render each frame as it is decoded, for interactive use where latency
    /// matters more than smoothness.
    /// </summary>
    public PlayoutDelayRange? RequestedPlayoutDelay { get; init; }
}
