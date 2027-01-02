namespace Agash.StreamTransport.Media;

/// <summary>A device a provider can write video to.</summary>
/// <param name="Provider">The provider's name.</param>
/// <param name="Id">The device, as the provider's <see cref="IVideoOutputProvider.CreateAsync"/> takes it.</param>
/// <param name="Name">
/// The name other software lists it under. <see cref="IVideoOutputProvider.CreateAsync"/> takes it too, and it is the one to
/// remember where the system numbers its devices anew.
/// </param>
/// <param name="State">Whether an output can be created on it now.</param>
public sealed record VideoOutputInfo(
    string Provider,
    string Id,
    string Name,
    VideoOutputState State
);
