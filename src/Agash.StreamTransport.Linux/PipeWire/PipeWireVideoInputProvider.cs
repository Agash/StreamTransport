using System.Collections.Immutable;
using System.Globalization;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PipeWire.NET;
using PipeWire.NET.Graph;

namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>
/// PipeWire video nodes as inputs: other applications' outputs (OBS, VTube Studio, a compositor's screen
/// capture) and the cameras PipeWire serves.
/// </summary>
/// <param name="connection">The shared daemon connection.</param>
/// <param name="loggerFactory">Where inputs log.</param>
public sealed class PipeWireVideoInputProvider(
    PipeWireConnection connection,
    ILoggerFactory? loggerFactory = null
) : IVideoInputProvider
{
    /// <inheritdoc/>
    public string Name => "pipewire";

    /// <inheritdoc/>
    public int Rank => 50;

    /// <inheritdoc/>
    public async ValueTask<ImmutableArray<VideoInputInfo>> GetInputsAsync(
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
        return [.. registry.Current.GetVideoSources().Select(Describe)];
    }

    /// <inheritdoc/>
    public async ValueTask<IVideoInput> OpenAsync(
        VideoInputInfo input,
        VideoInputRequest request,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(request);
        (PipeWireContext context, _) = await connection
            .GetAsync(cancellationToken)
            .ConfigureAwait(false);
        PipeWireVideoSourceOptions options = new()
        {
            TargetNodeId = uint.Parse(input.Id, CultureInfo.InvariantCulture),
            PreferredSize = request.Size ?? new VideoSize(1920, 1080),
            PreferredFrameRate = (int)Math.Round(request.FrameRate ?? 30),
        };
        return new VideoInput(new PipeWireVideoSource(context, options, loggerFactory), input);
    }

    // A camera PipeWire serves is keyed by its device node, so the V4L2 provider's input is the same one.
    private VideoInputInfo Describe(PipeWireNode node)
    {
        PipeWireProperties properties = node.Properties;
        string? path = properties.GetValueOrDefault("api.v4l2.path")
            ?? (
                properties.GetValueOrDefault("object.path") is { } objectPath
                && objectPath.StartsWith("v4l2:", StringComparison.Ordinal)
                    ? objectPath["v4l2:".Length..]
                    : null
            );
        bool camera =
            path is not null
            || properties.GetValueOrDefault("device.api") is "v4l2" or "libcamera"
            || properties.GetValueOrDefault("media.role") == "Camera";
        string id = node.Id.ToString(CultureInfo.InvariantCulture);
        return new VideoInputInfo(
            Name,
            id,
            node.Description ?? node.NodeName ?? id,
            camera ? MediaInputKind.Camera : MediaInputKind.Application,
            []
        )
        {
            DeviceKey = path,
            PublishedName = node.NodeName,
        };
    }
}
