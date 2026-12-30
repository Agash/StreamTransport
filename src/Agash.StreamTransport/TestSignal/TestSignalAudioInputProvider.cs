using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.TestSignal;

/// <summary>The test signal's audio as an input, named <c>test</c>: 48 kHz stereo, 10 ms frames.</summary>
/// <param name="generator">The signal; a shared one keeps video and audio aligned.</param>
/// <param name="loggerFactory">Where inputs log.</param>
public sealed class TestSignalAudioInputProvider(
    TestSignalGenerator generator,
    ILoggerFactory? loggerFactory = null
) : IAudioInputProvider
{
    /// <inheritdoc/>
    public string Name => "test";

    /// <inheritdoc/>
    public int Rank => 0;

    /// <inheritdoc/>
    public ValueTask<ImmutableArray<AudioInputInfo>> GetInputsAsync(
        CancellationToken cancellationToken
    ) =>
        ValueTask.FromResult<ImmutableArray<AudioInputInfo>>([
            new AudioInputInfo(Name, "signal", "Test signal", MediaInputKind.Generated),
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
    ) =>
        ValueTask.FromResult<IAudioInput>(
            new TestSignalAudioInput(generator, input, loggerFactory ?? NullLoggerFactory.Instance)
        );
}
