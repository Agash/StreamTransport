using System.Runtime.CompilerServices;

namespace Agash.StreamTransport.Media;

/// <summary>The transfer characteristic (ITU-T H.273 TransferCharacteristics).</summary>
public enum TransferFunction
{
    /// <summary>Not stated.</summary>
    Unspecified,

    /// <summary>BT.709.</summary>
    Bt709,

    /// <summary>sRGB (IEC 61966-2-1).</summary>
    Srgb,

    /// <summary>SMPTE ST 2084 perceptual quantiser (HDR10).</summary>
    Pq,

    /// <summary>Hybrid log-gamma (ARIB STD-B67).</summary>
    Hlg,

    /// <summary>Linear light.</summary>
    Linear,
}
