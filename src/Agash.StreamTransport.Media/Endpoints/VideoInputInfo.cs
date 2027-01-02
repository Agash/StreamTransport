using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>A video input a provider found.</summary>
/// <param name="Provider">The provider, as <see cref="IVideoInputProvider.Name"/>.</param>
/// <param name="Id">The provider's stable identifier for it: a device path, a sender name, a node id.</param>
/// <param name="Name">The name people know it by.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Modes">
/// The modes it can be opened in; empty when it delivers whatever its producer sends, as shared
/// application outputs do, or when the user has yet to let this application use it.
/// </param>
public sealed record VideoInputInfo(
    string Provider,
    string Id,
    string Name,
    MediaInputKind Kind,
    ImmutableArray<VideoInputMode> Modes
)
{
    /// <summary>
    /// Gets or initializes what identifies the hardware behind the input across providers, such as a camera's device node;
    /// null when there is none. Two providers' inputs with one key are one device.
    /// </summary>
    public string? DeviceKey { get; init; }

    /// <summary>
    /// Gets or initializes the name another application published the input under, where <see cref="Name"/> has more in it or something
    /// else; null when they are the same. An input opens by it too, as an output does by the name it is given.
    /// </summary>
    public string? PublishedName { get; init; }
}
