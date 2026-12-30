namespace Agash.StreamTransport.Adaptation.Tests;

// How the bottleneck treats packets.
public enum Bottleneck
{
    // A FIFO that drops what does not fit (tail drop).
    TailDrop,

    // A FIFO that marks CE once its queue passes a shallow threshold (an L4S step marker).
    L4sMarking,

    // A FIFO that marks CE once a standing queue builds (a classic ECN AQM such as PIE).
    ClassicMarking,

    // No queue: whatever exceeds the rate is dropped (a token-bucket policer).
    Policer,
}
