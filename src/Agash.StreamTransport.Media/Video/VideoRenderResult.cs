namespace Agash.StreamTransport.Media;

/// <summary>What became of a frame offered to a sink to draw into (<see cref="IVideoSink.Render"/>).</summary>
public enum VideoRenderResult
{
    /// <summary>
    /// The sink lent no surface for it, having none of its own or none for this format yet, or the
    /// renderer could not draw into the one lent: hand the frame to <see cref="IVideoFrameConsumer.OnFrame"/>.
    /// </summary>
    Unavailable,

    /// <summary>Drawn into the sink's surface and published.</summary>
    Rendered,

    /// <summary>
    /// Skipped: the sink's surfaces are all in use and a newer frame takes the next one, so the frame is
    /// not converted at all.
    /// </summary>
    Skipped,
}
