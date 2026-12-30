using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using AVFoundation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.MacOS.AVFoundation;

/// <summary>
/// Cameras through AVFoundation: built-in and external cameras, USB capture cards, Continuity Camera and
/// virtual cameras (camera extensions). Each frame is the camera's own IOSurface-backed buffer, lent to a
/// consumer on the GPU as an IOSurface and to others as its mapped memory; timestamps are the capture
/// times AVFoundation reports on the host clock, which is the media clock on macOS.
/// </summary>
/// <param name="loggerFactory">Where inputs log.</param>
public sealed partial class AVFoundationVideoInputProvider(ILoggerFactory? loggerFactory = null)
    : IVideoInputProvider
{
    private readonly ILoggerFactory _loggers = loggerFactory ?? NullLoggerFactory.Instance;

    /// <inheritdoc/>
    public string Name => "avfoundation";

    /// <inheritdoc/>
    public int Rank => 100;

    /// <inheritdoc/>
    public ValueTask<ImmutableArray<VideoInputInfo>> GetInputsAsync(
        CancellationToken cancellationToken
    )
    {
        using var discovery = AVCaptureDeviceDiscoverySession.Create(
            [
                AVCaptureDeviceType.BuiltInWideAngleCamera,
                AVCaptureDeviceType.External,
                AVCaptureDeviceType.ContinuityCamera,
            ],
            AVMediaTypes.Video,
            AVCaptureDevicePosition.Unspecified
        );
        return ValueTask.FromResult<ImmutableArray<VideoInputInfo>>([
            .. discovery
                .Devices.Select(d => new VideoInputInfo(
                    Name,
                    d.UniqueID,
                    d.LocalizedName,
                    MediaInputKind.Camera,
                    AVFoundationFormats.Modes(d)
                )
                {
                    DeviceKey = d.UniqueID,
                })
                .Where(static i => !i.Modes.IsEmpty),
        ]);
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

        // Without consent a capture session runs and delivers nothing; asking first makes the refusal
        // an error the caller sees. The first time, macOS asks the user.
        AVAuthorizationStatus status = AVCaptureDevice.GetAuthorizationStatus(
            AVAuthorizationMediaType.Video
        );
        if (status == AVAuthorizationStatus.NotDetermined)
        {
            status = await AVCaptureDevice
                .RequestAccessForMediaTypeAsync(AVAuthorizationMediaType.Video)
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false)
                ? AVAuthorizationStatus.Authorized
                : AVAuthorizationStatus.Denied;
        }

        if (status != AVAuthorizationStatus.Authorized)
        {
            throw new UnauthorizedAccessException(
                $"macOS has not let this application use cameras ({status}); allow it under Privacy & Security, Camera."
            );
        }

        VideoInputMode mode = request.Choose(input.Modes)
            ?? throw new NotSupportedException($"{input.Name} has no mode this provider delivers.");
        AVCaptureDevice device = AVCaptureDevice.DeviceWithUniqueID(input.Id)
            ?? throw new InvalidOperationException($"{input.Name} is gone.");
        return new AVFoundationVideoInput(input, mode, device, _loggers);
    }
}
