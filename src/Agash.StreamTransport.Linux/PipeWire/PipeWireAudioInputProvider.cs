using System.Collections.Immutable;
using System.Globalization;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PipeWire.NET;
using PipeWire.NET.Graph;

namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>The default PipeWire microphone, and what the default output plays.</summary>
/// <param name="connection">The shared daemon connection.</param>
/// <param name="loggerFactory">Where inputs log.</param>
public sealed class PipeWireAudioInputProvider(
    PipeWireConnection connection,
    ILoggerFactory? loggerFactory = null
) : IAudioInputProvider
{
    private const string Microphone = "default";
    private const string Output = "output";

    /// <inheritdoc/>
    public string Name => "pipewire";

    /// <inheritdoc/>
    public int Rank => 50;

    /// <inheritdoc/>
    public ValueTask<ImmutableArray<AudioInputInfo>> GetInputsAsync(
        CancellationToken cancellationToken
    ) =>
        ValueTask.FromResult<ImmutableArray<AudioInputInfo>>(
            OperatingSystem.IsLinux()
                ?
                [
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
                ]
                : []
        );

    /// <inheritdoc/>
    public async ValueTask<IAudioInput> OpenAsync(
        AudioInputInfo input,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(input);
        (PipeWireContext context, _) = await connection
            .GetAsync(cancellationToken)
            .ConfigureAwait(false);
        return new AudioInput(
            new PipeWireAudioSource(
                context,
                new PipeWireAudioOptions { CaptureOutput = input.Id == Output },
                loggerFactory
            ),
            input
        );
    }
}
