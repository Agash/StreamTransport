using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>Whether a video output can be created, and what stands in the way when it cannot.</summary>
/// <param name="Readiness">Whether it can be created.</param>
/// <param name="Reason">What stands in the way, for the application to put into words.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct VideoOutputState(
    VideoOutputReadiness Readiness,
    VideoOutputReason Reason
)
{
    /// <summary>Gets the state of an output that can be created now.</summary>
    public static VideoOutputState Ready => new(VideoOutputReadiness.Ready, VideoOutputReason.None);

    /// <summary>The state of an output that has to be set up first.</summary>
    /// <param name="reason">What is missing.</param>
    /// <returns>The state.</returns>
    public static VideoOutputState NeedsSetup(VideoOutputReason reason) =>
        new(VideoOutputReadiness.NeedsSetup, reason);

    /// <summary>The state of an output that cannot be created on this system.</summary>
    /// <param name="reason">Why not.</param>
    /// <returns>The state.</returns>
    public static VideoOutputState NotPossible(VideoOutputReason reason) =>
        new(VideoOutputReadiness.NotPossible, reason);
}
