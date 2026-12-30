namespace Agash.StreamTransport.Adaptation;

/// <summary>How a sender repairs loss.</summary>
/// <param name="FecGroupSize">
/// Media packets one FEC repair protects, or 0 for no FEC. One repair recovers one loss in its group.
/// </param>
/// <param name="Retransmit">Whether lost packets are retransmitted on request (NACK).</param>
public readonly record struct RecoveryPlan(int FecGroupSize, bool Retransmit)
{
    /// <summary>Gets a value indicating whether FEC repairs are sent.</summary>
    public bool Fec => FecGroupSize > 0;
}
