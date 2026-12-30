using System.Runtime.CompilerServices;

namespace Agash.StreamTransport.Media;

/// <summary>The colour primaries (ITU-T H.273 ColourPrimaries).</summary>
public enum ColorPrimaries
{
    /// <summary>Not stated.</summary>
    Unspecified,

    /// <summary>BT.601 (SMPTE 170M).</summary>
    Bt601,

    /// <summary>BT.709, which sRGB shares.</summary>
    Bt709,

    /// <summary>BT.2020.</summary>
    Bt2020,
}
