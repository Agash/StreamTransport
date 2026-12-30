namespace Agash.StreamTransport.Media;

/// <summary>
/// A consumer of frames that states what it accepts, so a producer (a decoder, a processor) can hand it
/// frames it takes without a conversion.
/// </summary>
public interface IVideoSink : IVideoFrameConsumer
{
    /// <summary>
    /// Gets how long a frame takes from this sink to the viewer (the compositor or application reading it),
    /// when the sink knows; null when it does not.
    /// </summary>
    TimeSpan? OutputLatency => null;

    /// <summary>Gets the storages, formats and GPU it accepts.</summary>
    /// <remarks>
    /// May change while frames flow, as when a consumer of the sink settles on one of several formats
    /// it offered. Whoever feeds the sink reads it for each frame and plans its conversion again when
    /// a different instance comes back, so a sink returns the same instance until what it accepts
    /// changes.
    /// </remarks>
    VideoConstraints Constraints { get; }

    /// <summary>
    /// Lends the surface the sink publishes its next frame from, for the length of the call: the renderer
    /// draws the frame into it, and the sink publishes it when the renderer returns true, so the picture
    /// is never copied into the sink.
    /// </summary>
    /// <typeparam name="TState">What the renderer needs, a borrowed frame included.</typeparam>
    /// <param name="format">The frame to be drawn, in a format and size the sink accepts.</param>
    /// <param name="state">Passed to the renderer.</param>
    /// <param name="render">Draws the frame into the target and returns whether it did.</param>
    /// <returns>
    /// Whether the frame was drawn and published, skipped, or left to
    /// <see cref="IVideoFrameConsumer.OnFrame"/>. By default a sink has no surface to lend.
    /// </returns>
    VideoRenderResult Render<TState>(
        VideoFormat format,
        scoped in TState state,
        VideoTargetRenderer<TState> render
    )
        where TState : allows ref struct => VideoRenderResult.Unavailable;
}
