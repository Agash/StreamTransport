using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>A family of video outputs: Spout senders, Syphon servers, PipeWire nodes, webcam devices, network streams.</summary>
public interface IVideoOutputProvider
{
    /// <summary>Gets the provider's name, used in output specs such as <c>syphon:Guest</c>.</summary>
    string Name { get; }

    /// <summary>Whether an output can be created now, and what is missing when it cannot.</summary>
    /// <remarks>It only looks: nothing is installed, loaded or opened for writing.</remarks>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <returns>The state.</returns>
    ValueTask<VideoOutputState> GetStateAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The devices this provider writes to, those in use or out of reach included. A provider that publishes under any name
    /// it is given has none.
    /// </summary>
    /// <param name="cancellationToken">Cancels the enumeration.</param>
    /// <returns>The devices.</returns>
    ValueTask<ImmutableArray<VideoOutputInfo>> GetOutputsAsync(
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<ImmutableArray<VideoOutputInfo>>([]);

    /// <summary>Publishes an output under a name.</summary>
    /// <param name="name">The name other software sees, or a device from <see cref="GetOutputsAsync"/>.</param>
    /// <param name="cancellationToken">Cancels creation.</param>
    /// <returns>The output.</returns>
    /// <exception cref="VideoOutputUnavailableException">Something stands in the way that the provider knows.</exception>
    ValueTask<IVideoOutput> CreateAsync(string name, CancellationToken cancellationToken);
}
