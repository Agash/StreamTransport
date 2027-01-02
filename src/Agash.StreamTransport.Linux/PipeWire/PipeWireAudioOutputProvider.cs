using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using PipeWire.NET;
using PipeWire.NET.Graph;

namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>Received audio played on a PipeWire sink, or into a microphone made for it.</summary>
/// <param name="connection">The shared daemon connection.</param>
public sealed class PipeWireAudioOutputProvider(PipeWireConnection connection)
    : IAudioOutputProvider
{
    // No sink has such a name: the part before the colon is the kind of output, and after it is the microphone's name.
    private const string MicrophonePrefix = "microphone:";

    /// <inheritdoc/>
    public string Name => "pipewire";

    /// <inheritdoc/>
    /// <remarks>
    /// The first entry leaves the choice to PipeWire's default; the others are sinks by node name, which
    /// survives restarts where a node ID does not.
    /// </remarks>
    public async ValueTask<ImmutableArray<AudioOutputInfo>> GetOutputsAsync(
        CancellationToken cancellationToken
    )
    {
        if (!OperatingSystem.IsLinux())
        {
            return [];
        }

        (_, PipeWireRegistry registry) = await connection
            .GetAsync(cancellationToken)
            .ConfigureAwait(false);
        // ! Sinks without a node name are filtered out.
        return
        [
            new AudioOutputInfo(Name, string.Empty, "Default output", IsDefault: true),
            .. registry
                .Current.GetAudioSinks()
                .Where(static sink => sink.Name is not null)
                .Select(sink => new AudioOutputInfo(
                    Name,
                    sink.Name!,
                    sink.Description ?? sink.Name!
                )),
        ];
    }

    /// <inheritdoc/>
    /// <remarks>The microphone is a node of the graph, and goes with the output.</remarks>
    public AudioOutputInfo? GetMicrophone(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return OperatingSystem.IsLinux()
            ? new AudioOutputInfo(Name, MicrophonePrefix + name, name) { RecordingName = name }
            : null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The name is a sink's node name from <see cref="GetOutputsAsync"/> or the id of <see cref="GetMicrophone"/>; empty or
    /// null plays on the default.
    /// </remarks>
    public async ValueTask<IAudioOutput> CreateAsync(
        string? name,
        CancellationToken cancellationToken
    )
    {
        (PipeWireContext context, _) = await connection
            .GetAsync(cancellationToken)
            .ConfigureAwait(false);
        PipeWireAudioSink sink = new(context, Options(name));
        return new AudioOutput(sink, Name, string.IsNullOrEmpty(name) ? "Default output" : name);
    }

    private static PipeWireAudioOptions? Options(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        return name.StartsWith(MicrophonePrefix, StringComparison.Ordinal)
            ? new PipeWireAudioOptions
            {
                NodeName = name[MicrophonePrefix.Length..],
                Microphone = true,
            }
            : new PipeWireAudioOptions { TargetObject = name };
    }
}
