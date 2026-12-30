namespace Agash.StreamTransport.Adaptation;

/// <summary>What became of a sent packet, as far as the sender can tell.</summary>
public enum PacketOutcome
{
    /// <summary>It arrived.</summary>
    Delivered,

    /// <summary>It was missing for longer than the reordering window: a loss event.</summary>
    Lost,

    /// <summary>
    /// It arrived after it was declared lost: it was reordered, not lost, and the reordering window grows to
    /// cover such delays.
    /// </summary>
    DeliveredLate,

    /// <summary>
    /// No feedback mentioned it, though a packet sent after it was delivered and a round trip has passed:
    /// the report covering it was lost. Neither delivered nor lost; a later report may still resolve it.
    /// </summary>
    Unreported,
}
