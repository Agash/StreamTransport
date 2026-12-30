using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using static FFmpeg.Interop.D3D12VAExtensions;
using static FFmpeg.Interop.VulkanExtensions;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>Finds out what a backend's encoders can do on a GPU by encoding through them.</summary>
/// <param name="spec">The backend.</param>
/// <param name="options">The application's options.</param>
/// <param name="loggerFactory">Logging.</param>
internal sealed partial class EncoderProbe(
    BackendSpec spec,
    FFmpegCodecOptions options,
    ILoggerFactory loggerFactory
)
{
    // The other side of a size probe: thin, so a probe at 8192 costs little, and above every encoder's
    // minimum.
    private const int Thin = 256;

    // The Media formats a probe tries, most preferred first.
    private static readonly ImmutableArray<PixelFormat> _candidates =
    [
        PixelFormat.Nv12,
        PixelFormat.I420,
        PixelFormat.P010,
        PixelFormat.Bgra,
        PixelFormat.Rgba,
    ];

    // The sides tried, largest first: the 8K and 4K limits encoders have, and 2048, which every one takes.
    private static readonly int[] _sides = [8192, 4096, 2048];

    private readonly ILogger _logger = loggerFactory.CreateLogger<EncoderProbe>();

    /// <summary>
    /// Opens the encoder for real and encodes a few frames through the system-memory path, which every backend takes; a
    /// driver without the codec, a missing GPU and an absent runtime all fail here. An encoder that takes only surfaces is
    /// offered the formats its device holds, which are more than it encodes (a Vulkan device holds BGRA, a Vulkan H.264
    /// encoder takes only YUV), so each of those is tried and only the ones that encode are kept; an encoder with its own
    /// formats is tried on its first that works.
    /// </summary>
    /// <param name="codec">The encoder.</param>
    /// <param name="id">What it encodes.</param>
    /// <param name="adapter">The GPU.</param>
    /// <returns>What it can do; null when it does not work.</returns>
    public EncoderAbilities? Run(FF.Codec codec, VideoCodecId id, FF.GpuAdapter? adapter)
    {
        // Encoders this machine lacks fail loudly in FFmpeg's log; the outcome is logged here instead.
        using FF.FFmpegLogging.DemotionScope demoted = FF.FFmpegLogging.Demote();
        ImmutableArray<PixelFormat> candidates = FormatsFor(codec, adapter);
        if (candidates.IsEmpty)
        {
            LogProbeFailed(
                _logger,
                codec.Name,
                "it takes none of the Media pixel formats",
                exception: null
            );
            return null;
        }

        bool surfacesOnly = !candidates.Any(f => EncoderInputs.Takes(codec, Formats.ToFFmpeg(f)));
        ImmutableArray<PixelFormat>.Builder working = ImmutableArray.CreateBuilder<PixelFormat>();
        bool? forcesKeyframes = null;
        RateChange rateChange = RateChange.Reopen;
        Exception? failure = null;
        foreach (PixelFormat format in candidates)
        {
            try
            {
                (bool forces, RateChange rate) = Exercise(codec, id, adapter, format);
                if (forcesKeyframes is null)
                {
                    forcesKeyframes = forces;
                    rateChange = rate;
                }

                working.Add(format);
                if (!surfacesOnly)
                {
                    break;
                }
            }
            catch (Exception ex)
                when (ex
                        is FF.FFmpegException
                            or NotSupportedException
                            or InvalidOperationException
                            or ArgumentException
                )
            {
                LogFormatRefused(_logger, codec.Name, format, ex.Message);
                failure ??= ex;
            }
        }

        if (forcesKeyframes is not { } forced)
        {
            LogProbeFailed(_logger, codec.Name, failure?.Message ?? "no format encoded", failure);
            return null;
        }

        // Constrained Baseline, which may be all a receiver takes, is opened as well: a driver
        // can lack it (Vulkan Video on NVIDIA) while encoding its default profile.
        bool constrainedBaseline =
            id != VideoCodecId.H264
            || (
                EncoderSettings.H264ProfileOptions(codec.Name, H264Profile.ConstrainedBaseline)
                    is { } baselineOptions
                && (
                    baselineOptions.IsEmpty
                    || TryExercise(codec, id, adapter, working[0], baselineOptions)
                )
            );
        VideoSize largest = MaximumSize(codec, id, adapter, working[0]);
        LogProbeSucceeded(
            _logger,
            codec.Name,
            adapter?.Name ?? "default",
            rateChange,
            forced,
            largest.Width,
            largest.Height
        );
        return new EncoderAbilities(
            surfacesOnly
                ? working.DrainToImmutable()
                : [.. candidates.SkipWhile(f => !working.Contains(f))],
            largest,
            rateChange,
            forced,
            constrainedBaseline
        );
    }

    // The driver's own answer where its API has one, ahead of opening an encoder it cannot run.
    private static bool DriverEncodes(FF.HardwareDevice device, FF.CodecId codec)
    {
        if (device.Type == FF.HardwareDeviceType.Vulkan)
        {
            return device.CanVulkanEncode(codec);
        }

        return device.Type != FF.HardwareDeviceType.D3D12VA
            || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240)
            || device.CanD3D12Encode(codec);
    }

    [LoggerMessage(
        EventId = 1010,
        Level = LogLevel.Debug,
        Message = "{Encoder} works on {Adapter} (a rate change: {RateChange}, forced keyframes: {ForcesKeyframes}, largest picture {Width}x{Height})"
    )]
    private static partial void LogProbeSucceeded(
        ILogger logger,
        string encoder,
        string adapter,
        RateChange rateChange,
        bool forcesKeyframes,
        int width,
        int height
    );

    [LoggerMessage(
        EventId = 1012,
        Level = LogLevel.Debug,
        Message = "{Encoder} does not encode {Format}: {Reason}"
    )]
    private static partial void LogFormatRefused(
        ILogger logger,
        string encoder,
        PixelFormat format,
        string reason
    );

    [LoggerMessage(
        EventId = 1011,
        Level = LogLevel.Debug,
        Message = "{Encoder} is unavailable: {Reason}"
    )]
    private static partial void LogProbeFailed(
        ILogger logger,
        string encoder,
        string reason,
        Exception? exception
    );

    [LoggerMessage(
        EventId = 1013,
        Level = LogLevel.Debug,
        Message = "{Encoder} does not encode H.264 Constrained Baseline: {Reason}"
    )]
    private static partial void LogProfileRefused(ILogger logger, string encoder, string reason);

    private bool TryExercise(
        FF.Codec codec,
        VideoCodecId id,
        FF.GpuAdapter? adapter,
        PixelFormat format,
        ImmutableDictionary<string, string> profileOptions
    )
    {
        try
        {
            _ = Exercise(codec, id, adapter, format, profileOptions);
            return true;
        }
        catch (Exception ex)
            when (ex
                    is FF.FFmpegException
                        or NotSupportedException
                        or InvalidOperationException
                        or ArgumentException
            )
        {
            LogProfileRefused(_logger, codec.Name, ex.Message);
            return false;
        }
    }

    // Encodes five frames of one format: the third asks for a keyframe, to learn whether the encoder
    // honours a forced picture type or has to be reopened for one, and the rate halves before the fourth,
    // to learn whether it takes that while running and whether it starts again with a keyframe. A driver
    // can refuse what the encoder's API has, so only trying tells. Returns both.
    private (bool ForcesKeyframes, RateChange RateChange) Exercise(
        FF.Codec codec,
        VideoCodecId id,
        FF.GpuAdapter? adapter,
        PixelFormat format,
        ImmutableDictionary<string, string>? profileOptions = null,
        VideoSize? frameSize = null,
        int frames = 5
    )
    {
        VideoSize size = frameSize ?? new VideoSize(256, 256);
        int area = size.Width * size.Height;
        byte[] pixels = new byte[PlaneLayout.PackedSize(format, size)];
        if (format is PixelFormat.Nv12 or PixelFormat.I420)
        {
            pixels.AsSpan(0, area).Fill(16);
            pixels.AsSpan(area).Fill(128);
        }

        using FFmpegVideoEncoder encoder = Trial(
            codec,
            id,
            adapter,
            format,
            size,
            profileOptions ?? []
        );
        KeyframeRecorder consumer = new();
        bool retargeted = false;
        for (int i = 0; i < frames; i++)
        {
            if (i == 3)
            {
                retargeted = encoder.TryRetarget(500_000);
            }

            VideoFrame frame = new(
                new CpuImage(PlaneLayout.Packed(format, size)),
                new VideoFormat(format, size.Width, size.Height),
                MediaTimestamp.Observed(new MediaTime(i * 33_333_333L)),
                pixels
            );
            encoder.Encode(in frame, new EncodeRequest(Keyframe: i is 0 or 2), consumer);
        }

        encoder.Flush(consumer);
        bool keyframes = consumer.Keyframes is [true, false, true, ..];
        if (!retargeted)
        {
            return (keyframes, RateChange.Reopen);
        }

        return consumer.Keyframes is [_, _, _, true, ..] or [_, _, _, _, true, ..]
            ? (keyframes, RateChange.Keyframe)
            : (keyframes, RateChange.InPlace);
    }

    // An encoder taken to do everything, so that what it is asked for reaches FFmpeg's.
    private FFmpegVideoEncoder Trial(
        FF.Codec codec,
        VideoCodecId id,
        FF.GpuAdapter? adapter,
        PixelFormat format,
        VideoSize size,
        ImmutableDictionary<string, string> profileOptions
    ) =>
        new(
            new EncoderSetup(
                spec,
                codec,
                new VideoEncoderConfiguration(
                    new VideoCodecFormat(id),
                    size,
                    new RateTarget(1_000_000, 30)
                ),
                new VideoEncoderInfo(
                    codec.Name,
                    spec.IsHardware,
                    VideoConstraints.Cpu(format),
                    2,
                    2,
                    size,
                    RateChange.InPlace
                ),
                adapter,
                options.For(codec.Name, EncodeTuning.Interactive, profileOptions),
                ForcesKeyframes: true
            ),
            loggerFactory.CreateLogger<FFmpegVideoEncoder>(),
            metrics: null,
            TimeProvider.System
        );

    // The Media formats the encoder takes: its own software formats, or for an encoder that takes
    // only surfaces, the formats its device's surfaces hold.
    private ImmutableArray<PixelFormat> FormatsFor(FF.Codec codec, FF.GpuAdapter? adapter)
    {
        ImmutableArray<PixelFormat>.Builder formats = ImmutableArray.CreateBuilder<PixelFormat>();
        foreach (PixelFormat candidate in _candidates)
        {
            if (EncoderInputs.Takes(codec, Formats.ToFFmpeg(candidate)))
            {
                formats.Add(candidate);
            }
        }

        if (formats.Count > 0 || spec.DeviceType is not { } type)
        {
            return formats.DrainToImmutable();
        }

        try
        {
            using FF.HardwareDevice device = SharedDevices.Open(type, adapter);
            if (!DriverEncodes(device, codec.Id))
            {
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    string reason = $"the {type} driver has no encoder for it";
                    LogProbeFailed(_logger, codec.Name, reason, exception: null);
                }

                return [];
            }

            FF.HardwareFrameConstraints constraints = device.GetFrameConstraints();
            foreach (PixelFormat candidate in _candidates)
            {
                if (constraints.SoftwareFormats.Contains(Formats.ToFFmpeg(candidate)))
                {
                    formats.Add(candidate);
                }
            }
        }
        catch (Exception ex) when (ex is FF.FFmpegException or NotSupportedException)
        {
            // No device of the backend's API on that GPU: the backend cannot encode there.
            LogProbeFailed(_logger, codec.Name, ex.Message, ex);
        }

        return formats.DrainToImmutable();
    }

    // The largest picture the encoder takes: what its device's frames allow, narrowed to what the encoder
    // opens at. Hardware encoders stop short of their textures' limits (every H.264 encoder here at 4096
    // columns, against 16384-texel textures), and a packed alpha frame doubles one side, so each side is
    // tried on a thin picture, which keeps the probe cheap.
    private VideoSize MaximumSize(
        FF.Codec codec,
        VideoCodecId id,
        FF.GpuAdapter? adapter,
        PixelFormat format
    )
    {
        VideoSize device = DeviceMaximumSize(adapter);
        return new VideoSize(
            Largest(device.Width, side => new VideoSize(side, Thin)),
            Largest(device.Height, side => new VideoSize(Thin, side))
        );

        int Largest(int limit, Func<int, VideoSize> picture)
        {
            foreach (int side in _sides)
            {
                if (side <= limit && Opens(codec, id, adapter, format, picture(side)))
                {
                    return side;
                }
            }

            return Math.Min(limit, _sides[^1]);
        }
    }

    private bool Opens(
        FF.Codec codec,
        VideoCodecId id,
        FF.GpuAdapter? adapter,
        PixelFormat format,
        VideoSize size
    )
    {
        try
        {
            _ = Exercise(codec, id, adapter, format, frameSize: size, frames: 1);
            return true;
        }
        catch (Exception ex)
            when (ex
                    is FF.FFmpegException
                        or NotSupportedException
                        or InvalidOperationException
                        or ArgumentException
            )
        {
            // Deliberately not logged: a size the encoder refuses is what this probe looks for.
            return false;
        }
    }

    private VideoSize DeviceMaximumSize(FF.GpuAdapter? adapter)
    {
        const int Fallback = 8192;
        if (spec.DeviceType is not { } type)
        {
            return new VideoSize(Fallback, Fallback);
        }

        try
        {
            using FF.HardwareDevice device = SharedDevices.Open(type, adapter);
            FF.HardwareFrameConstraints constraints = device.GetFrameConstraints();
            return new VideoSize(
                constraints.MaxWidth > 0 ? constraints.MaxWidth : Fallback,
                constraints.MaxHeight > 0 ? constraints.MaxHeight : Fallback
            );
        }
        catch (Exception ex) when (ex is FF.FFmpegException or NotSupportedException)
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                string backend = spec.Backend.ToString();
                LogProbeFailed(_logger, backend, ex.Message, ex);
            }

            return new VideoSize(Fallback, Fallback);
        }
    }

    private sealed class KeyframeRecorder : IEncodedVideoConsumer
    {
        public List<bool> Keyframes { get; } = [];

        public void OnEncoded(in EncodedVideoFrame frame) => Keyframes.Add(frame.Keyframe);
    }
}
