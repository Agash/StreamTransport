using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>Where one plane of a CPU frame is: its offset into the frame's memory and its row pitch.</summary>
/// <param name="Offset">Bytes from the start of the frame's memory to the plane.</param>
/// <param name="Stride">Bytes from one row to the next.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct VideoPlane(int Offset, int Stride);
