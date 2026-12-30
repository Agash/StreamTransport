using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using static Agash.StreamTransport.Linux.V4l2.V4l2Native;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>Where a plane of the picture is in a driver's buffer.</summary>
/// <param name="Memory">The memory plane it is in.</param>
/// <param name="Offset">Where it starts there, in bytes.</param>
/// <param name="Stride">Its row pitch, in bytes.</param>
internal readonly record struct CapturePlane(int Memory, int Offset, int Stride);
