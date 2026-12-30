using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>
/// A surface a sink lends for one frame: the one it publishes from, for what produces the frame to draw
/// into directly.
/// </summary>
/// <param name="Storage">
/// The surface. Its synchronisation says how drawing is ordered before the sink publishes: a Direct3D 12
/// target names the queue (<see cref="D3D12Sync.ReleaseQueue"/>) to make wait for the drawing; an
/// IOSurface target names a Metal shared event (<see cref="IOSurfaceImage.SharedEvent"/>) for the drawing
/// to signal to <see cref="IOSurfaceImage.SignalValue"/> when it completes; a target that names nothing
/// is published as soon as the renderer returns, so the drawing has finished by then.
/// </param>
/// <param name="Format">The frame the surface holds.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct VideoTarget(VideoStorage Storage, VideoFormat Format);
