namespace Agash.StreamTransport.Media;

/// <summary>An audio output: received audio played on a device or published to other software.</summary>
public interface IAudioOutput : IAudioSink, IDisposable
{
    /// <summary>Gets the provider that made it.</summary>
    string Provider { get; }

    /// <summary>Gets the device or name it plays to.</summary>
    string Name { get; }
}
