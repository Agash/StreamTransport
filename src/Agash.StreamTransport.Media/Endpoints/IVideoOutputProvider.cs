using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>A family of video outputs: Spout senders, Syphon servers, PipeWire nodes, network streams.</summary>
public interface IVideoOutputProvider
{
    /// <summary>The provider's name, used in output specs such as <c>syphon:Guest</c>.</summary>
    string Name { get; }

    /// <summary>Publishes an output under a name.</summary>
    /// <param name="name">The name other software sees.</param>
    /// <param name="cancellationToken">Cancels creation.</param>
    /// <returns>The output.</returns>
    ValueTask<IVideoOutput> CreateAsync(string name, CancellationToken cancellationToken);
}
