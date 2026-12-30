namespace Agash.StreamTransport.Media;

/// <summary>
/// Converts frames between pixel formats, sizes, colours, storages and alpha layouts, on one device.
/// Frames it hands on are valid for the call; they are retained through <see cref="VideoFrame.Retain"/>.
/// </summary>
public interface IVideoProcessor : IDisposable
{
    /// <summary>Gets what it produces.</summary>
    VideoProcessorInfo Info { get; }

    /// <summary>Processes a frame and hands the result to the consumer.</summary>
    /// <remarks>
    /// It may return before the device is done: the consumer then gets the frame with the signal to wait for, or is
    /// called later, on another thread. A processor that calls later limits how much it has underway and waits here at
    /// that limit, so a slow device or consumer slows the source down and frames do not pile up.
    /// </remarks>
    /// <param name="frame">The frame, as described when the processor was made.</param>
    /// <param name="consumer">Where the result goes.</param>
    void Process(in VideoFrame frame, IVideoFrameConsumer consumer);

    /// <summary>
    /// Processes a frame straight into a surface a sink lent, instead of a surface of its own. Its work
    /// is ordered before the sink publishes the surface as the target's storage asks.
    /// </summary>
    /// <param name="frame">The frame, as described when the processor was made.</param>
    /// <param name="target">The lent surface, in the format this processor produces.</param>
    /// <returns>
    /// Whether it rendered the frame; false, leaving the target untouched, when it cannot write that
    /// surface (another GPU, storage, format or size). By default a processor renders only into its own.
    /// </returns>
    bool TryProcess(in VideoFrame frame, in VideoTarget target) => false;
}
