using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>What a video device node answers when it is opened and asked for its capabilities.</summary>
/// <param name="Error">The error number, 0 when it answered.</param>
/// <param name="Driver">The name of its driver.</param>
/// <param name="Card">The name people know it by.</param>
/// <param name="Capabilities">What it can do as it is now, in <c>V4L2_CAP</c> bits.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct V4l2Node(int Error, string Driver, string Card, uint Capabilities);
