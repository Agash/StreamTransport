namespace Agash.StreamTransport.Adaptation;

/// <summary>What one piece of feedback says about a sent packet.</summary>
/// <param name="Id">The packet's <see cref="SentPacket.Id"/>.</param>
/// <param name="Received">Whether the receiver had it when it reported.</param>
/// <param name="ArrivedAt">
/// When it arrived, on the receiver's clock, when the feedback says (RFC 8888 does per packet; QUIC
/// acknowledgements do not). Only differences between arrivals are meaningful across the two clocks.
/// </param>
/// <param name="Ecn">The ECN codepoint it arrived with.</param>
public readonly record struct PacketReport(
    long Id,
    bool Received,
    TimeSpan? ArrivedAt,
    EcnCodepoint Ecn
);
