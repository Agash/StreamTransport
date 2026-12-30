namespace Agash.StreamTransport.Adaptation;

/// <summary>What the pacer does next: send a packet, wait, or wait for packets.</summary>
/// <param name="Packet">The packet to send now, if one may go.</param>
/// <param name="Wait">How long until the next packet may go, when none may go now; null when the queue is empty.</param>
internal readonly record struct PacingStep(PacedPacket? Packet, TimeSpan? Wait);
