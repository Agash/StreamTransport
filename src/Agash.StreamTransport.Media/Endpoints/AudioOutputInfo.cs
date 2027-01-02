namespace Agash.StreamTransport.Media;

/// <summary>An audio output device a provider can play on.</summary>
/// <param name="Provider">The provider's name.</param>
/// <param name="Id">The device, as the provider's <see cref="IAudioOutputProvider.CreateAsync"/> takes it.</param>
/// <param name="Name">A name to show.</param>
/// <param name="IsDefault">Whether it is the system's default output.</param>
public sealed record AudioOutputInfo(
    string Provider,
    string Id,
    string Name,
    bool IsDefault = false
)
{
    /// <summary>
    /// Gets or initializes the name of the microphone that carries what is played on this output, as other applications list
    /// it; null when there is none.
    /// </summary>
    public string? RecordingName { get; init; }
}
