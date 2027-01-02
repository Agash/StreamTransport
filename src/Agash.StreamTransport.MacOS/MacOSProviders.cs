using System.Collections.Immutable;
using Agash.StreamTransport.MacOS.Audio;
using Agash.StreamTransport.MacOS.Syphon;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Syphon.NET;

namespace Agash.StreamTransport.MacOS;

/// <summary>
/// Syphon servers as inputs: OBS, VTube Studio, Resolume and anything else sharing over Syphon. The
/// directory of servers lives as long as the provider; its announcements arrive on the main run loop,
/// which an AppKit application serves and a console host serves with <see cref="SyphonMainLoop"/>.
/// </summary>
/// <param name="loggerFactory">Where inputs log.</param>
/// <param name="timeProvider">The clock the first listing waits on; the system's when null.</param>
public sealed class SyphonVideoInputProvider(
    ILoggerFactory? loggerFactory = null,
    TimeProvider? timeProvider = null
) : IVideoInputProvider, IDisposable
{
    // How long servers get to answer a new directory. They answer the moment their main run loop turns.
    private static readonly TimeSpan AnswerTime = TimeSpan.FromMilliseconds(500);

    private readonly Lazy<SyphonServerDirectory> _directory = new(() =>
        new SyphonServerDirectory(
            new SyphonServerDirectoryOptions
            {
                LoggerFactory = loggerFactory ?? NullLoggerFactory.Instance,
                TimeProvider = timeProvider ?? TimeProvider.System,
            }
        )
    );
    private readonly Lazy<Task> _answered = new(() =>
        Task.Delay(AnswerTime, timeProvider ?? TimeProvider.System)
    );

    /// <inheritdoc/>
    public string Name => "syphon";

    /// <inheritdoc/>
    public int Rank => 50;

    /// <inheritdoc/>
    /// <remarks>
    /// A new directory knows no servers until they answer it, and nothing says when the last one has, so the
    /// first listing gives them half a second. From then on the directory is current.
    /// </remarks>
    public async ValueTask<ImmutableArray<VideoInputInfo>> GetInputsAsync(
        CancellationToken cancellationToken
    )
    {
        SyphonServerDirectory directory = _directory.Value;
        await _answered.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. directory.Servers.Select(s => new VideoInputInfo(
                Name,
                s.Id,
                Title(s),
                MediaInputKind.Application,
                []
            )
            {
                PublishedName = s.Name,
            }),
        ];
    }

    /// <inheritdoc/>
    public async ValueTask<IVideoInput> OpenAsync(
        VideoInputInfo input,
        VideoInputRequest request,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(input);
        SyphonServerDescription server = await _directory
            .Value.WaitForServerAsync(s => s.Id == input.Id, cancellationToken)
            .ConfigureAwait(false);
        return new VideoInput(new SyphonVideoSource(server, loggerFactory: loggerFactory), input);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_directory.IsValueCreated)
        {
            _directory.Value.Dispose();
        }
    }

    // What people see: the server's name with its application's, or the application's alone.
    private static string Title(SyphonServerDescription server) =>
        server.Name.Length == 0 ? server.ApplicationName
        : server.ApplicationName.Length == 0 ? server.Name
        : $"{server.ApplicationName} - {server.Name}";
}

/// <summary>Received video published as a Syphon server.</summary>
/// <param name="loggerFactory">Where outputs log.</param>
public sealed class SyphonVideoOutputProvider(ILoggerFactory? loggerFactory = null)
    : IVideoOutputProvider
{
    /// <inheritdoc/>
    public string Name => "syphon";

    /// <inheritdoc/>
    public ValueTask<VideoOutputState> GetStateAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(
            OperatingSystem.IsMacOS()
                ? VideoOutputState.Ready
                : VideoOutputState.NotPossible(VideoOutputReason.SystemNotSupported)
        );

    /// <inheritdoc/>
    public ValueTask<IVideoOutput> CreateAsync(string name, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IVideoOutput>(
            new VideoOutput(new SyphonVideoSink(name, loggerFactory: loggerFactory), Name, name)
        );
}

/// <summary>The default Core Audio input.</summary>
/// <param name="loggerFactory">Where inputs log.</param>
public sealed class CoreAudioInputProvider(ILoggerFactory? loggerFactory = null)
    : IAudioInputProvider
{
    /// <inheritdoc/>
    public string Name => "coreaudio";

    /// <inheritdoc/>
    public int Rank => 100;

    /// <inheritdoc/>
    public ValueTask<ImmutableArray<AudioInputInfo>> GetInputsAsync(
        CancellationToken cancellationToken
    ) =>
        ValueTask.FromResult<ImmutableArray<AudioInputInfo>>([
            new AudioInputInfo(
                Name,
                "default",
                "Default input",
                MediaInputKind.Microphone,
                IsDefault: true
            ),
        ]);

    /// <inheritdoc/>
    public ValueTask<IAudioInput> OpenAsync(
        AudioInputInfo input,
        CancellationToken cancellationToken
    ) =>
        ValueTask.FromResult<IAudioInput>(
            new AudioInput(new CoreAudioSource(loggerFactory), input)
        );
}

/// <summary>Received audio played on the default Core Audio output.</summary>
/// <param name="loggerFactory">Where outputs log.</param>
public sealed class CoreAudioOutputProvider(ILoggerFactory? loggerFactory = null)
    : IAudioOutputProvider
{
    /// <inheritdoc/>
    public string Name => "coreaudio";

    /// <inheritdoc/>
    public ValueTask<ImmutableArray<AudioOutputInfo>> GetOutputsAsync(
        CancellationToken cancellationToken
    ) =>
        ValueTask.FromResult<ImmutableArray<AudioOutputInfo>>(
            OperatingSystem.IsMacOS()
                ?
                [
                    .. CoreAudioDevices
                        .ListOutputs()
                        .Select(output => new AudioOutputInfo(
                            Name,
                            output.Uid,
                            output.Name,
                            output.IsDefault
                        )),
                ]
                : []
        );

    /// <inheritdoc/>
    /// <remarks>The name is a device UID from <see cref="GetOutputsAsync"/>; null plays on the default device.</remarks>
    public ValueTask<IAudioOutput> CreateAsync(string? name, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IAudioOutput>(
            new AudioOutput(new CoreAudioSink(loggerFactory, name), Name, name ?? "Default output")
        );
}
