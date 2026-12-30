using System.Runtime.CompilerServices;

namespace Agash.StreamTransport.Media;

/// <summary>
/// Pixels in CPU memory. The bytes themselves are the frame's planes (<see cref="VideoFrame.GetPlane"/>), which a borrowed
/// frame only holds for the call it is passed to; this describes their layout.
/// </summary>
/// <param name="Planes">Each plane's offset into the frame's memory and its row pitch.</param>
public readonly record struct CpuImage(PlaneLayout Planes);
