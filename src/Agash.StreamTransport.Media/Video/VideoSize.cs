using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>A size in pixels.</summary>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct VideoSize(int Width, int Height);
