namespace Agash.StreamTransport.Media;

/// <summary>An open audio input.</summary>
public interface IAudioInput : IAudioSource, IDisposable
{
    /// <summary>Gets what was opened.</summary>
    AudioInputInfo Info { get; }
}
