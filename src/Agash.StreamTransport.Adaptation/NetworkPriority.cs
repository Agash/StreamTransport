namespace Agash.StreamTransport.Adaptation;

/// <summary>How important an application's media is relative to its other traffic (RFC 8837 section 5).</summary>
public enum NetworkPriority
{
    /// <summary>Less than best effort.</summary>
    VeryLow,

    /// <summary>Best effort: no marking.</summary>
    Low,

    /// <summary>Audio expedited, video assured with medium drop precedence.</summary>
    Medium,

    /// <summary>Audio expedited, video assured with low drop precedence.</summary>
    High,
}
