using System.Runtime.CompilerServices;

namespace Agash.StreamTransport.Media;

/// <summary>Where subsampled chroma samples sit relative to luma.</summary>
public enum ChromaSiting
{
    /// <summary>Not stated: consumers assume <see cref="Left"/>.</summary>
    Unspecified,

    /// <summary>Horizontally with the left luma sample, vertically between rows (MPEG-2, H.264 default).</summary>
    Left,

    /// <summary>Between luma samples both ways (JPEG, MPEG-1).</summary>
    Center,

    /// <summary>With the top-left luma sample (BT.2020, HEVC 4:2:2 and 4:4:4 default).</summary>
    TopLeft,
}
