using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>A family of audio inputs: devices of a platform audio API, loopback, network streams.</summary>
public interface IAudioInputProvider
{
    /// <summary>Gets the provider's name, used in input specs.</summary>
    string Name { get; }

    /// <summary>Gets how strongly this provider is preferred for an input several find; higher wins.</summary>
    int Rank { get; }

    /// <summary>The inputs present now.</summary>
    /// <param name="cancellationToken">Cancels the enumeration.</param>
    /// <returns>The inputs; empty when the provider cannot run here.</returns>
    ValueTask<ImmutableArray<AudioInputInfo>> GetInputsAsync(CancellationToken cancellationToken);

    /// <summary>Opens an input this provider found.</summary>
    /// <param name="input">The input.</param>
    /// <param name="cancellationToken">Cancels opening.</param>
    /// <returns>The open input.</returns>
    ValueTask<IAudioInput> OpenAsync(AudioInputInfo input, CancellationToken cancellationToken);
}
