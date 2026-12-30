using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>
/// A family of video inputs: cameras through a platform API, shared application outputs, network
/// streams. Register one in DI to make its inputs available to <c>MediaDevices</c>; a host adds its own
/// (NDI, a game capture) the same way the built-in ones are added.
/// </summary>
public interface IVideoInputProvider
{
    /// <summary>Gets the provider's name, used in input specs such as <c>spout:OBS</c>.</summary>
    string Name { get; }

    /// <summary>
    /// Gets how strongly this provider is preferred for an input several of them find; higher wins. Native
    /// camera APIs rank above the FFmpeg fallback.
    /// </summary>
    int Rank { get; }

    /// <summary>The inputs present now.</summary>
    /// <param name="cancellationToken">Cancels the enumeration.</param>
    /// <returns>The inputs; empty when the provider cannot run here.</returns>
    ValueTask<ImmutableArray<VideoInputInfo>> GetInputsAsync(CancellationToken cancellationToken);

    /// <summary>Opens an input this provider found.</summary>
    /// <param name="input">The input.</param>
    /// <param name="request">What to capture; ignored by inputs without modes.</param>
    /// <param name="cancellationToken">Cancels opening.</param>
    /// <returns>The open input.</returns>
    ValueTask<IVideoInput> OpenAsync(
        VideoInputInfo input,
        VideoInputRequest request,
        CancellationToken cancellationToken
    );
}
