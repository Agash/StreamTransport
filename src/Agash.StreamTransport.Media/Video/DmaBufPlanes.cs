using System.Runtime.CompilerServices;

namespace Agash.StreamTransport.Media;

/// <summary>The planes of a DMA-BUF, inline.</summary>
[InlineArray(VideoPlanes.MaximumPlanes)]
public struct DmaBufPlanes
{
    private DmaBufPlane _first;
}
