namespace Agash.StreamTransport.Media;

/// <summary>An open video input: frames flow to the consumers connected to it until it is disposed.</summary>
public interface IVideoInput : IVideoSource, IDisposable
{
    /// <summary>Gets what was opened.</summary>
    VideoInputInfo Info { get; }

    /// <summary>Gets the mode it captures in; null when it delivers whatever its producer sends.</summary>
    VideoInputMode? Mode { get; }
}
