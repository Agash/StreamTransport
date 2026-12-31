using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Adaptation;

/// <summary>
/// Marks a packet that says when it left the <see cref="Pacer"/>, for the transport to write that in as it goes. It
/// travels with the packet, so one dropped from the queue takes its mark along.
/// </summary>
/// <param name="Position">Where the time goes, counted from the packet's first byte.</param>
/// <param name="CaptureNtp">What the time counts from: the frame's capture, as a 64-bit NTP timestamp.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct PacerExitMark(int Position, ulong CaptureNtp);
