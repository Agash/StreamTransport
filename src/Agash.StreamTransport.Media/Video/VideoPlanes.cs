using System.Runtime.CompilerServices;

namespace Agash.StreamTransport.Media;

/// <summary>The planes of a frame, up to four, inline so a layout costs no allocation.</summary>
[InlineArray(MaximumPlanes)]
public struct VideoPlanes
{
    /// <summary>The most planes a frame has.</summary>
    public const int MaximumPlanes = 4;

    private VideoPlane _first;
}
