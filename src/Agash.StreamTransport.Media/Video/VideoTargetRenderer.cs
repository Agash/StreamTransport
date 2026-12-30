namespace Agash.StreamTransport.Media;

/// <summary>Draws a frame into a surface a sink lent (<see cref="IVideoSink.Render"/>).</summary>
/// <typeparam name="TState">What it needs, a borrowed frame included.</typeparam>
/// <param name="target">The lent surface.</param>
/// <param name="state">What the caller passed.</param>
/// <returns>Whether it drew the frame; false leaves the surface unpublished.</returns>
public delegate bool VideoTargetRenderer<TState>(in VideoTarget target, scoped in TState state)
    where TState : allows ref struct;
