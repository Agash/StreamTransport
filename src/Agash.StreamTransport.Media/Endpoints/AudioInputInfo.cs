using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>An audio input a provider found.</summary>
/// <param name="Provider">The provider, as <see cref="IAudioInputProvider.Name"/>.</param>
/// <param name="Id">The provider's stable identifier for it.</param>
/// <param name="Name">The name people know it by.</param>
/// <param name="Kind">What it is.</param>
/// <param name="IsDefault">Whether the platform treats it as the default of its kind.</param>
public sealed record AudioInputInfo(
    string Provider,
    string Id,
    string Name,
    MediaInputKind Kind,
    bool IsDefault = false
);
