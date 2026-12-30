using System.Runtime.CompilerServices;

namespace Agash.StreamTransport.Media;

/// <summary>The YUV to RGB matrix (ITU-T H.273 MatrixCoefficients).</summary>
public enum ColorMatrix
{
    /// <summary>Not stated: consumers assume BT.709 for HD and BT.601 below.</summary>
    Unspecified,

    /// <summary>BT.601.</summary>
    Bt601,

    /// <summary>BT.709.</summary>
    Bt709,

    /// <summary>BT.2020 non-constant luminance.</summary>
    Bt2020,

    /// <summary>RGB: no matrix.</summary>
    Identity,
}
