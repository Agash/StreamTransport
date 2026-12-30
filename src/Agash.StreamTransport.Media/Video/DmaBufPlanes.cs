using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Agash.StreamTransport.Media;

/// <summary>The planes of a DMA-BUF, inline.</summary>
[InlineArray(VideoPlanes.MaximumPlanes)]
[SuppressMessage(
    "Performance",
    "CA1815",
    Justification = "A buffer read by index; nothing compares two."
)]
public struct DmaBufPlanes
{
    private DmaBufPlane _first;
}
