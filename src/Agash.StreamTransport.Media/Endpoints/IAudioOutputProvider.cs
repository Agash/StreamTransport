using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>A family of audio outputs: devices of a platform audio API, virtual nodes, network streams.</summary>
public interface IAudioOutputProvider
{
    /// <summary>Gets the provider's name, used in output specs.</summary>
    string Name { get; }

    /// <summary>The devices this provider can play on now; none lists only its default device.</summary>
    /// <param name="cancellationToken">Cancels the enumeration.</param>
    /// <returns>The devices.</returns>
    ValueTask<ImmutableArray<AudioOutputInfo>> GetOutputsAsync(
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<ImmutableArray<AudioOutputInfo>>([]);

    /// <summary>Makes an output.</summary>
    /// <param name="name">The device or published name; null for the default device.</param>
    /// <param name="cancellationToken">Cancels creation.</param>
    /// <returns>The output.</returns>
    ValueTask<IAudioOutput> CreateAsync(string? name, CancellationToken cancellationToken);
}
