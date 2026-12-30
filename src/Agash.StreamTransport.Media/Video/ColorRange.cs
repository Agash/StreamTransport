using System.Runtime.CompilerServices;

namespace Agash.StreamTransport.Media;

/// <summary>Whether sample values span the full range or the video range.</summary>
public enum ColorRange
{
    /// <summary>Not stated: consumers assume limited for YUV and full for RGB.</summary>
    Unspecified,

    /// <summary>Video (studio) range: Y 16-235, chroma 16-240 at 8 bits.</summary>
    Limited,

    /// <summary>Full range: 0-255 at 8 bits.</summary>
    Full,
}
