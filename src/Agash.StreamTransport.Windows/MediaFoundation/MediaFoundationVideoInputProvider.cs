using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Native;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.Windows.MediaFoundation;

/// <summary>
/// Cameras, USB capture cards and HDMI receivers through Media Foundation, including virtual cameras
/// registered with the Frame Server. Uncompressed modes are delivered as the camera sends them; a camera
/// that sends only MJPEG is left to a fallback provider.
/// </summary>
/// <remarks>
/// Windows asks the user the first time an application opens a camera. Listing never causes that question: until the
/// user has allowed cameras they are listed without modes, and opening one asks.
/// </remarks>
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
        bool awaitsTheUser = AppAccessCheck.CamerasAwaitTheUser;
        if (awaitsTheUser)
        {
            LogAwaitsTheUser();
        }

        foreach ((string name, string link) in MediaFoundationPlatform.Cameras())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((awaitsTheUser ? [] : Modes(name, link)) is { } modes)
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
    /// <exception cref="UnauthorizedAccessException">The user has not let this application use cameras.</exception>
    public async ValueTask<IVideoInput> OpenAsync(
        VideoInputInfo input,
        VideoInputRequest request,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(request);
        if (!AppAccessCheck.CamerasAwaitTheUser)
        {
            return Opened(input, request);
        }

        // Windows holds the call until the user has answered its question, which a cancelled caller does not wait for.
        Task<MediaFoundationVideoInput> opening = Task.Run(
            () => Opened(input, request),
            cancellationToken
        );
        try
        {
            return await opening.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _ = CloseLateAsync(opening);
            throw;
        }
    }

    private static ImmutableArray<VideoInputMode> ModesOf(string link)
    {
        using MediaFoundationReader reader = new(link);
        return [.. reader.NativeModes().Select(static native => native.Mode).Distinct()];
    }

    // Nobody waits for it any more; a refusal is over with the caller.
    private static async Task CloseLateAsync(Task<MediaFoundationVideoInput> opening)
    {
        await ((Task)opening).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (opening.IsCompletedSuccessfully)
        {
            (await opening.ConfigureAwait(false)).Dispose();
        }
    }

    private MediaFoundationVideoInput Opened(VideoInputInfo input, VideoInputRequest request)
    {
        VideoInputInfo known = input.Modes.IsEmpty
            ? input with
            {
                Modes = ModesOf(input.Id),
            }
            : input;
        VideoInputMode mode = request.Choose(known.Modes)
            ?? throw new NotSupportedException($"{input.Name} has no mode this provider delivers.");
        return new MediaFoundationVideoInput(known, mode, _loggers);
    }

    // The modes a camera offers that the media model has; null when it is not to be listed.
    private ImmutableArray<VideoInputMode>? Modes(string name, string link)
    {
        try
        {
            ImmutableArray<VideoInputMode> modes = ModesOf(link);
            if (!modes.IsEmpty)
            {
                return modes;
            }

            LogNoModes(name);
        }
        catch (UnauthorizedAccessException exception)
        {
            // The switch for all desktop applications is off; Windows states nothing about this one then.
            LogAccessDenied(exception, name);
            return [];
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
        "Windows' camera privacy settings refuse this application access to {Camera}; it is listed without its modes. Allow camera access for desktop apps (Settings, Privacy and security, Camera)."
    )]
    private partial void LogAccessDenied(Exception exception, string camera);

    [LoggerMessage(
        2343,
        LogLevel.Information,
        "The user has not let this application use cameras; they are listed without their modes."
    )]
    private partial void LogAwaitsTheUser();
}
