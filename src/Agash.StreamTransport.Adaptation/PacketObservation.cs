using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Adaptation;

/// <summary>A sent packet's outcome, resolved from feedback.</summary>
/// <param name="Packet">The packet.</param>
/// <param name="Outcome">What became of it.</param>
/// <param name="ArrivedAt">When it arrived on the receiver's clock, when known.</param>
/// <param name="Ecn">The ECN codepoint it arrived with.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct PacketObservation(
    SentPacket Packet,
    PacketOutcome Outcome,
    TimeSpan? ArrivedAt,
    EcnCodepoint Ecn
);
