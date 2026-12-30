using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>One plane of a DMA-BUF.</summary>
/// <param name="Fd">The file descriptor, borrowed.</param>
/// <param name="Offset">Where the plane starts in the buffer.</param>
/// <param name="Stride">Bytes per row.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct DmaBufPlane(int Fd, int Offset, int Stride);
