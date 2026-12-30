using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>An open audio input.</summary>
public interface IAudioInput : IAudioSource, IDisposable
{
    /// <summary>What was opened.</summary>
    AudioInputInfo Info { get; }
}
