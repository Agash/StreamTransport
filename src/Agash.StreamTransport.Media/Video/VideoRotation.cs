using System.Runtime.CompilerServices;

namespace Agash.StreamTransport.Media;

/// <summary>A quarter-turn rotation.</summary>
public enum VideoRotation
{
    /// <summary>Upright.</summary>
    None,

    /// <summary>90 degrees clockwise.</summary>
    Clockwise90,

    /// <summary>180 degrees.</summary>
    Rotate180,

    /// <summary>90 degrees counter-clockwise.</summary>
    CounterClockwise90,
}
