using System.Runtime.CompilerServices;

namespace Agash.StreamTransport.Media;

/// <summary>How to turn the buffer to show the picture upright: rotation after an optional mirror.</summary>
/// <param name="Rotation">The rotation.</param>
/// <param name="Mirrored">Whether the buffer is mirrored left to right before the rotation.</param>
public readonly record struct VideoOrientation(VideoRotation Rotation, bool Mirrored = false);
