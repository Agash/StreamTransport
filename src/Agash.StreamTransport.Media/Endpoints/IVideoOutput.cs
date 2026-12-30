using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>A video output: received video published where other software can take it.</summary>
public interface IVideoOutput : IVideoSink, IDisposable
{
    /// <summary>The provider that made it.</summary>
    string Provider { get; }

    /// <summary>The name it is published under.</summary>
    string Name { get; }
}
