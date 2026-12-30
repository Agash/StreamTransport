using System.Globalization;

namespace Agash.StreamTransport.Media;

/// <summary>The H.264 profiles a session negotiates.</summary>
public enum H264Profile
{
    /// <summary>Constrained Baseline: no B-slices, no CABAC, no FMO or ASO. Every decoder takes it.</summary>
    ConstrainedBaseline,

    /// <summary>Baseline.</summary>
    Baseline,

    /// <summary>Main.</summary>
    Main,

    /// <summary>Constrained High: High with no B-slices and progressive frames only.</summary>
    ConstrainedHigh,

    /// <summary>High.</summary>
    High,

    /// <summary>High 4:4:4 Predictive.</summary>
    PredictiveHigh444,
}
