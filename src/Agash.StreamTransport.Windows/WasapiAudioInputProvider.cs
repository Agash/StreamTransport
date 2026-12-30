using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Wasapi;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Windows;

/// <summary>The default WASAPI capture device, and what the default output plays.</summary>
/// <param name="loggerFactory">Where inputs log.</param>
public sealed class WasapiAudioInputProvider(ILoggerFactory? loggerFactory = null)
    : IAudioInputProvider
{
    private const string Microphone = "default";
    private const string Output = "output";

    /// <inheritdoc/>
    public string Name => "wasapi";

    /// <inheritdoc/>
    public int Rank => 100;

    /// <inheritdoc/>
    public ValueTask<ImmutableArray<AudioInputInfo>> GetInputsAsync(
        CancellationToken cancellationToken
    ) =>
        ValueTask.FromResult<ImmutableArray<AudioInputInfo>>([
            new AudioInputInfo(
                Name,
                Microphone,
                "Default input",
                MediaInputKind.Microphone,
                IsDefault: true
            ),
            new AudioInputInfo(
                Name,
                Output,
                "Default output",
                MediaInputKind.Loopback,
                IsDefault: true
            ),
        ]);

    /// <inheritdoc/>
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "Goes to the caller, which disposes it."
    )]
    public ValueTask<IAudioInput> OpenAsync(
        AudioInputInfo input,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(input);
        return ValueTask.FromResult<IAudioInput>(
            new AudioInput(
                new WasapiAudioSource(
                    input.Id == Output
                        ? WasapiEndpoint.DefaultOutputLoopback
                        : WasapiEndpoint.DefaultCapture,
                    loggerFactory
                ),
                input
            )
        );
    }
}
