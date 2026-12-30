namespace Agash.StreamTransport.Media;

/// <summary>What a processor produces.</summary>
/// <param name="ImplementationName">Which implementation, for logs.</param>
/// <param name="IsHardwareAccelerated">Whether it runs on a GPU.</param>
/// <param name="Output">The frames it produces.</param>
public sealed record VideoProcessorInfo(
    string ImplementationName,
    bool IsHardwareAccelerated,
    VideoStreamDescription Output
);
