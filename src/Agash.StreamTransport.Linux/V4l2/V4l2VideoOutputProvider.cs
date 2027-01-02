using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>
/// Received video as a webcam: frames written to a v4l2loopback device, which video calls, browsers and
/// OBS open as a camera. The output is named by the device's path or card name.
/// </summary>
public sealed class V4l2VideoOutputProvider : IVideoOutputProvider
{
    private readonly ILoggerFactory _loggers;
    private readonly V4l2OutputDevices _devices;

    /// <summary>Initializes a new instance of the <see cref="V4l2VideoOutputProvider"/> class.</summary>
    /// <param name="loggerFactory">Where outputs log.</param>
    public V4l2VideoOutputProvider(ILoggerFactory? loggerFactory = null)
    {
        _loggers = loggerFactory ?? NullLoggerFactory.Instance;
        _devices = new V4l2OutputDevices(
            "/",
            new V4l2NodeReader(),
            _loggers.CreateLogger<V4l2VideoOutputProvider>()
        );
    }

    /// <inheritdoc/>
    public string Name => "v4l2";

    /// <inheritdoc/>
    /// <remarks>Ready when a device is free, whichever program made it.</remarks>
    public ValueTask<VideoOutputState> GetStateAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(
            OperatingSystem.IsLinux()
                ? _devices.StateOf(_devices.List(Name, cancellationToken))
                : VideoOutputState.NotPossible(VideoOutputReason.SystemNotSupported)
        );

    /// <inheritdoc/>
    public ValueTask<ImmutableArray<VideoOutputInfo>> GetOutputsAsync(
        CancellationToken cancellationToken
    ) =>
        ValueTask.FromResult(
            OperatingSystem.IsLinux() ? _devices.List(Name, cancellationToken) : []
        );

    /// <inheritdoc/>
    /// <remarks>
    /// The name is a device from <see cref="GetOutputsAsync"/>, by its path or its name, or the path of another device that
    /// takes video.
    /// </remarks>
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "Goes to the caller, which disposes it."
    )]
    public ValueTask<IVideoOutput> CreateAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ImmutableArray<VideoOutputInfo> devices = _devices.List(Name, cancellationToken);
        bool isPath = name.StartsWith("/dev/", StringComparison.Ordinal);
        if (isPath && !File.Exists(name))
        {
            throw new VideoOutputUnavailableException(
                VideoOutputReason.NoDevice,
                $"There is no device {name}."
            );
        }

        // A link such as /dev/v4l/by-path/... leads to the node the devices are listed by.
        string id = isPath
            ? File.ResolveLinkTarget(name, returnFinalTarget: true)?.FullName ?? name
            : name;
        VideoOutputInfo? device = devices.FirstOrDefault(d =>
            string.Equals(d.Id, id, StringComparison.Ordinal)
        )
            ?? devices.FirstOrDefault(d =>
                string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)
            )
            ?? OfSeveral(devices, name);
        if (device is { State: { Readiness: not VideoOutputReadiness.Ready } state })
        {
            throw new VideoOutputUnavailableException(
                state.Reason,
                $"The V4L2 output device '{name}' cannot be written to: {state.Reason}."
            );
        }

        if (device is null && !isPath)
        {
            VideoOutputState all = _devices.StateOf(devices);
            throw new VideoOutputUnavailableException(
                devices.IsEmpty ? all.Reason : VideoOutputReason.NoDevice,
                $"There is no V4L2 output device '{name}'."
            );
        }

        return ValueTask.FromResult<IVideoOutput>(
            new V4l2VideoOutput(Name, device?.Id ?? id, _loggers)
        );
    }

    // The name several devices share: a free one of them when there is one.
    private static VideoOutputInfo? OfSeveral(
        ImmutableArray<VideoOutputInfo> devices,
        string name
    ) =>
        devices
            .Where(d =>
                string.Equals(d.Name, $"{name} ({d.Id})", StringComparison.OrdinalIgnoreCase)
            )
            .OrderBy(static d => d.State.Readiness)
            .FirstOrDefault();
}
