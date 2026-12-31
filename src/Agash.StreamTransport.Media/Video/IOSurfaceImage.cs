#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>An IOSurface (macOS), shared with Metal, Core Video and VideoToolbox.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct IOSurfaceImage
{
    /// <summary>Initializes a new instance of the <see cref="IOSurfaceImage"/> struct: an IOSurface.</summary>
    /// <param name="surface">The IOSurfaceRef, borrowed.</param>
    /// <param name="device">The GPU the surface was last written on; null when its producer does not say.</param>
    /// <param name="sharedEvent">An MTLSharedEvent to wait on before reading, or zero.</param>
    /// <param name="signalValue">
    /// The value <paramref name="sharedEvent"/> reaches when the producer is done.
    /// </param>
    /// <safety>
    /// <paramref name="surface"/> is an IOSurfaceRef and <paramref name="sharedEvent"/> zero or an MTLSharedEvent, both
    /// alive as long as the frame that carries them.
    /// </safety>
    public unsafe IOSurfaceImage(
        nint surface,
        GpuIdentity? device,
        nint sharedEvent = 0,
        ulong signalValue = 0
    )
    {
        Surface = surface;
        Device = device;
        SharedEvent = sharedEvent;
        SignalValue = signalValue;
    }

    /// <summary>Gets the IOSurfaceRef, borrowed.</summary>
    public nint Surface { get; }

    /// <summary>Gets the GPU the surface was last written on; null when its producer does not say.</summary>
    public GpuIdentity? Device { get; }

    /// <summary>Gets an MTLSharedEvent to wait on before reading, or zero.</summary>
    public nint SharedEvent { get; }

    /// <summary>Gets the value <see cref="SharedEvent"/> reaches when the producer is done.</summary>
    public ulong SignalValue { get; }
}
