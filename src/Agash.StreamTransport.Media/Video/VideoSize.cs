using System.Runtime.CompilerServices;

namespace Agash.StreamTransport.Media;

/// <summary>A size in pixels.</summary>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
public readonly record struct VideoSize(int Width, int Height);
