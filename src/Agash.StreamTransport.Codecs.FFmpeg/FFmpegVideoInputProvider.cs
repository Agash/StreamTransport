using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// Cameras through FFmpeg's capture devices (<c>dshow</c> on Windows, <c>v4l2</c> on Linux,
/// <c>avfoundation</c> on macOS): the fallback for a device the platform's own provider cannot open, and
/// the way to cameras that send only MJPEG, which it decodes. It ranks below the native providers.
/// </summary>
/// <param name="loggerFactory">Where inputs log.</param>
/// <param name="timeProvider">The clock timing an open, or the system clock.</param>
public sealed class FFmpegVideoInputProvider(
    ILoggerFactory? loggerFactory = null,
    TimeProvider? timeProvider = null
) : IVideoInputProvider
{
    // A device that is listed but delivers nothing holds the first read for good, and DirectShow's read
    // waits without checking FFmpeg's interrupt callback, so the wait has to give up from outside.
    private static readonly TimeSpan _openTimeout = TimeSpan.FromSeconds(10);

    private readonly ILoggerFactory _loggers = loggerFactory ?? NullLoggerFactory.Instance;
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <inheritdoc/>
    public string Name => "ffmpeg";

    /// <inheritdoc/>
    public int Rank => 10;

    // The platform's capture format.
    internal static string DeviceFormat
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                return "dshow";
            }

            return OperatingSystem.IsMacOS() ? "avfoundation" : "v4l2";
        }
    }

    /// <inheritdoc/>
    public ValueTask<ImmutableArray<VideoInputInfo>> GetInputsAsync(
        CancellationToken cancellationToken
    )
    {
        ImmutableArray<FF.CaptureDevice> devices = FF.MediaReader.ListDevices(DeviceFormat);
        return ValueTask.FromResult<ImmutableArray<VideoInputInfo>>([
            .. devices
                .Where(static d =>
                    d.MediaTypes.IsEmpty || d.MediaTypes.Contains(FF.MediaType.Video)
                )
                .Select(d => new VideoInputInfo(
                    Name,
                    d.Name,
                    d.Description.Length > 0 ? d.Description : d.Name,
                    MediaInputKind.Camera,
                    []
                )
                {
                    // A V4L2 node is the same device the V4L2 provider lists.
                    DeviceKey = d.Name.StartsWith("/dev/", StringComparison.Ordinal)
                        ? d.Name
                        : null,
                }),
        ]);
    }

    /// <inheritdoc/>
    [SuppressMessage(
        "Design",
        "MA0045",
        Justification = "Closes a device that opened after everyone stopped waiting, on whatever thread opened it."
    )]
    public async ValueTask<IVideoInput> OpenAsync(
        VideoInputInfo input,
        VideoInputRequest request,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(request);
        Dictionary<string, string> options = [with(StringComparer.Ordinal)];
        if (request.Size is { } size)
        {
            options["video_size"] = string.Create(
                CultureInfo.InvariantCulture,
                $"{size.Width}x{size.Height}"
            );
        }

        if (request.FrameRate is { } rate)
        {
            options["framerate"] = rate.ToString(CultureInfo.InvariantCulture);
        }

        string device = DeviceFormat == "dshow" ? $"video={input.Id}" : input.Id;
        Task<FF.MediaReader> opening = Task.Run(
            () => FF.MediaReader.OpenDevice(DeviceFormat, device, options, cancellationToken),
            CancellationToken.None
        );
        FF.MediaReader reader;
        try
        {
            reader = await opening
                .WaitAsync(_openTimeout, _time, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (FF.FFmpegException exception)
        {
            throw new IOException($"FFmpeg could not open {input.Name}.", exception);
        }
        catch (Exception exception)
            when (exception is TimeoutException or OperationCanceledException)
        {
            // The open cannot be stopped; whatever it produces later is released here.
            _ = opening.ContinueWith(
                static finished =>
                {
                    if (finished.IsCompletedSuccessfully)
                    {
                        finished.Result.Dispose();
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );
            if (exception is TimeoutException)
            {
                throw new IOException($"{input.Name} delivered nothing.", exception);
            }

            throw;
        }

        return new FFmpegVideoInput(input, reader, _loggers);
    }
}
