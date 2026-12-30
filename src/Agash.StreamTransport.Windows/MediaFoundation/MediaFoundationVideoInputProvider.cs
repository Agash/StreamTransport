using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.Windows.MediaFoundation;

/// <summary>
/// Cameras, USB capture cards and HDMI receivers through Media Foundation, including virtual cameras
/// registered with the Frame Server. Uncompressed modes are delivered as the camera sends them; a camera
/// that sends only MJPEG is left to a fallback provider.
/// </summary>
/// <param name="loggerFactory">Where inputs log.</param>
public sealed partial class MediaFoundationVideoInputProvider(ILoggerFactory? loggerFactory = null)
    : IVideoInputProvider
{
    private readonly ILoggerFactory _loggers = loggerFactory ?? NullLoggerFactory.Instance;
    private readonly ILogger _logger = (
        loggerFactory ?? NullLoggerFactory.Instance
    ).CreateLogger<MediaFoundationVideoInputProvider>();

    /// <inheritdoc/>
    public string Name => "mediafoundation";

    /// <inheritdoc/>
    public int Rank => 100;

    /// <inheritdoc/>
    public ValueTask<ImmutableArray<VideoInputInfo>> GetInputsAsync(
        CancellationToken cancellationToken
    )
    {
        ImmutableArray<VideoInputInfo>.Builder inputs =
            ImmutableArray.CreateBuilder<VideoInputInfo>();
        foreach ((string name, string link) in MediaFoundationPlatform.Cameras())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Modes(name, link) is { } modes)
            {
                inputs.Add(
                    new VideoInputInfo(Name, link, name, MediaInputKind.Camera, modes)
                    {
                        DeviceKey = link,
                    }
                );
            }
        }

        return ValueTask.FromResult(inputs.ToImmutable());
    }

    /// <inheritdoc/>
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "Goes to the caller, which disposes it."
    )]
    public ValueTask<IVideoInput> OpenAsync(
        VideoInputInfo input,
        VideoInputRequest request,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(request);
        VideoInputMode mode = request.Choose(input.Modes)
            ?? throw new NotSupportedException($"{input.Name} has no mode this provider delivers.");
        return ValueTask.FromResult<IVideoInput>(
            new MediaFoundationVideoInput(input, mode, _loggers)
        );
    }

    // The modes a camera offers that the media model has; null when it is not to be listed.
    private ImmutableArray<VideoInputMode>? Modes(string name, string link)
    {
        try
        {
            using MediaFoundationReader reader = new(link);
            ImmutableArray<VideoInputMode> modes =
            [
                .. reader.NativeModes().Select(static native => native.Mode).Distinct(),
            ];
            if (!modes.IsEmpty)
            {
                return modes;
            }

            LogNoModes(name);
        }
        catch (UnauthorizedAccessException exception)
        {
            // Windows' camera privacy settings refuse this application (E_ACCESSDENIED).
            LogAccessDenied(exception, name);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A camera another application holds exclusively cannot be asked its modes now.
            LogUnreadable(exception, name);
        }

        return null;
    }

    [LoggerMessage(
        2340,
        LogLevel.Warning,
        "{Camera} could not be asked its modes; it is not listed now."
    )]
    private partial void LogUnreadable(Exception exception, string camera);

    [LoggerMessage(
        2341,
        LogLevel.Information,
        "{Camera} sends no uncompressed format this provider delivers; it is not listed."
    )]
    private partial void LogNoModes(string camera);

    [LoggerMessage(
        2342,
        LogLevel.Warning,
        "Windows' camera privacy settings refuse this application access to {Camera}; it is not listed. Allow camera access for desktop apps (Settings, Privacy and security, Camera)."
    )]
    private partial void LogAccessDenied(Exception exception, string camera);
}
