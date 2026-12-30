namespace Agash.StreamTransport.Adaptation;

/// <summary>What a congestion controller answers with a smaller window.</summary>
internal enum CongestionSignal
{
    /// <summary>Nothing.</summary>
    None,

    /// <summary>Packets were lost.</summary>
    Loss,

    /// <summary>Packets arrived marked as having met congestion.</summary>
    Marks,

    /// <summary>The queue on the path grew.</summary>
    QueueDelay,
}
