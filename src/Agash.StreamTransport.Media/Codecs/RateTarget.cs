using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>A rate-control target, reconfigurable while encoding.</summary>
/// <param name="BitsPerSecond">The target bit rate.</param>
/// <param name="FramesPerSecond">The frame rate the rate control plans for.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct RateTarget(long BitsPerSecond, double FramesPerSecond);
