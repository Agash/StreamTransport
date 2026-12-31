using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Adaptation;

/// <summary>What a sender's loss repair is planned from.</summary>
/// <param name="LossFraction">The path's packet loss, smoothed, before any repair.</param>
/// <param name="RoundTrip">The smoothed round trip.</param>
/// <param name="BitsPerSecond">The media target rate.</param>
/// <param name="FramesPerSecond">The frame rate sent.</param>
/// <param name="PacketsPerFrame">The packets a frame takes on average.</param>
/// <param name="PlayoutBudget">
/// How long the receiver holds a frame before it plays, when known (the playout delay the sender asked
/// for): a retransmission that cannot arrive within it is wasted.
/// </param>
/// <param name="RepairWindow">
/// The longest time a repair and what it protects may span, when agreed: a sender keeps to it (RFC 8627 section 1.1.8).
/// </param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct RecoveryInputs(
    double LossFraction,
    TimeSpan RoundTrip,
    long BitsPerSecond,
    double FramesPerSecond,
    double PacketsPerFrame,
    TimeSpan? PlayoutBudget = null,
    TimeSpan? RepairWindow = null
);
