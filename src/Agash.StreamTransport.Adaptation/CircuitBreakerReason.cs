namespace Agash.StreamTransport.Adaptation;

/// <summary>Why a <see cref="CircuitBreaker"/> left <see cref="CircuitBreakerState.Closed"/>.</summary>
public enum CircuitBreakerReason
{
    /// <summary>It has not tripped.</summary>
    None,

    /// <summary>No feedback came back for three reporting intervals: the receiver or the return path is gone.</summary>
    FeedbackTimeout,

    /// <summary>Feedback keeps showing that the media sent is not arriving: the forward path failed.</summary>
    MediaTimeout,

    /// <summary>The send rate stayed above ten times what TCP would get on the path.</summary>
    Congestion,
}
