using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Spout;
using Agash.StreamTransport.Windows.Wasapi;
using Microsoft.Extensions.Logging;
using Spout2.NET;

namespace Agash.StreamTransport.Windows;

/// <summary>Received audio played on the default WASAPI output.</summary>
/// <param name="loggerFactory">Where outputs log.</param>
public sealed class WasapiAudioOutputProvider(ILoggerFactory? loggerFactory = null)
    : IAudioOutputProvider
{
    /// <inheritdoc/>
    public string Name => "wasapi";

    /// <inheritdoc/>
    public ValueTask<ImmutableArray<AudioOutputInfo>> GetOutputsAsync(
        CancellationToken cancellationToken
    ) =>
        new(
            Task.Run(
                () =>
                    WasapiDevices
                        .Outputs()
                        .Select(output => new AudioOutputInfo(
                            Name,
                            output.Id,
                            output.Name,
                            output.IsDefault
                        ))
                        .ToImmutableArray(),
                cancellationToken
            )
        );

    /// <inheritdoc/>
    /// <remarks>The name is a device ID from <see cref="GetOutputsAsync"/>; null plays on the default device.</remarks>
    public ValueTask<IAudioOutput> CreateAsync(string? name, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IAudioOutput>(
            new AudioOutput(
                new WasapiAudioSink(loggerFactory, name),
                Name,
                name ?? "Default output"
            )
        );
}
