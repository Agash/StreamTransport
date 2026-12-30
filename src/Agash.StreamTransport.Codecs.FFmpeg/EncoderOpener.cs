using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// Opens the FFmpeg encoder of a setup, as often as it is needed. It holds no state, so a worker opens one while another
/// encodes.
/// </summary>
/// <param name="setup">What to open.</param>
/// <param name="logger">Logging.</param>
/// <param name="metrics">The instruments; none for a probe.</param>
/// <param name="time">The clock an open is timed on.</param>
internal sealed partial class EncoderOpener(
    EncoderSetup setup,
    ILogger logger,
    FFmpegCodecMetrics? metrics,
    TimeProvider time
)
{
    /// <summary>
    /// The colour a stream signals: the configuration's, else the first frame's, else BT.709 in video range, which HD
    /// capture produces and every WebRTC peer assumes. The coded picture is Y'CbCr 4:2:0 whatever the input, so an RGB
    /// input's colour is signalled as what the encoder converted it to.
    /// </summary>
    /// <param name="frame">The first frame's colour.</param>
    /// <returns>The colour.</returns>
    public VideoColor SignalledColor(VideoColor frame)
    {
        VideoColor configured = setup.Configuration.Color;
        VideoColor color = configured != default ? configured : frame;
        return (color != default ? color : VideoColor.Bt709).ConvertedTo(PixelFormat.I420);
    }

    /// <summary>Opens an encoder on an input.</summary>
    /// <param name="input">The input.</param>
    /// <param name="storage">The storage of the frames it takes.</param>
    /// <param name="rate">The rate.</param>
    /// <param name="color">The colour the stream signals.</param>
    /// <param name="reason">Why it opens: start, storage, keyframe, rate or frame_rate.</param>
    /// <returns>The encoder.</returns>
    public OpenedEncoder Open(
        EncoderInput input,
        VideoStorageKind storage,
        RateTarget rate,
        VideoColor color,
        string reason
    )
    {
        long started = time.GetTimestamp();
        OpenedEncoder opened = new(
            FF.Encoder.Create(setup.Codec, Options(input, rate, color)),
            rate
        );
        VideoSize size = setup.Configuration.Size;
        if (logger.IsEnabled(LogLevel.Information))
        {
            string options = EncoderSettings.Describe(setup.Options);
            LogOpened(
                logger,
                setup.Info.ImplementationName,
                storage,
                size.Width,
                size.Height,
                rate.BitsPerSecond,
                options
            );
        }

        metrics?.EncoderOpens.Add(
            1,
            FFmpegCodecMetrics.Codec(setup.Codec.Name),
            FFmpegCodecMetrics.Reason(reason)
        );
        metrics?.EncoderOpenDuration.Record(
            time.GetElapsedTime(started).TotalSeconds,
            FFmpegCodecMetrics.Codec(setup.Codec.Name)
        );
        return opened;
    }

    private static FF.Rational FrameRate(double framesPerSecond)
    {
        if (framesPerSecond <= 0)
        {
            return new FF.Rational(30, 1);
        }

        return
            Math.Abs(framesPerSecond - Math.Round(framesPerSecond, MidpointRounding.ToEven)) < 1e-6
            ? new FF.Rational((int)Math.Round(framesPerSecond, MidpointRounding.ToEven), 1)
            : new FF.Rational(
                (int)Math.Round(framesPerSecond * 1000, MidpointRounding.ToEven),
                1000
            );
    }

    [LoggerMessage(
        EventId = 1000,
        Level = LogLevel.Information,
        Message = "Opened {Encoder} for {Storage} input at {Width}x{Height}, {BitsPerSecond} b/s ({Options})"
    )]
    private static partial void LogOpened(
        ILogger logger,
        string encoder,
        VideoStorageKind storage,
        int width,
        int height,
        long bitsPerSecond,
        string options
    );

    private FF.VideoEncoderOptions Options(EncoderInput input, RateTarget rate, VideoColor color)
    {
        VideoEncoderConfiguration configuration = setup.Configuration;
        VideoSize size = configuration.Size;

        // The range describes the samples the encoder is handed: RGB is full range, and the encoder converts it to the
        // coded range itself (VideoToolbox has no BGRA in any other range).
        ColorRange range = Formats.FromFFmpeg(input.ContextFormat)
            is PixelFormat.Bgra
                or PixelFormat.Rgba
            ? ColorRange.Full
            : color.Range;
        return new FF.VideoEncoderOptions
        {
            Width = size.Width,
            Height = size.Height,
            PixelFormat = input.ContextFormat,
            TimeBase = CodecTime.Base,
            FrameRate = FrameRate(rate.FramesPerSecond),
            GopSize = EncoderSettings.GopSize(configuration.KeyframeInterval, rate.FramesPerSecond),
            MaxBFrames = 0,
            BitRate = rate.BitsPerSecond,
            MaxRate = setup.Ceiling?.For(rate, size) ?? rate.BitsPerSecond,
            BufferSize = setup.BufferSize(rate.BitsPerSecond),
            LowDelay =
                configuration.Alpha != AlphaLayout.Layer
                || EncoderSettings.LowDelayWithAlphaLayer(setup.Codec.Name),
            HardwareFrames = input.Pool,
            HardwareDevice = input.Pool is null ? input.Device : null,
            ColorRange = range == ColorRange.Unspecified ? null : Formats.ToFFmpeg(range),
            ColorPrimaries =
                color.Primaries == ColorPrimaries.Unspecified
                    ? null
                    : Formats.ToFFmpeg(color.Primaries),
            ColorTransfer =
                color.Transfer == TransferFunction.Unspecified
                    ? null
                    : Formats.ToFFmpeg(color.Transfer),
            ColorSpace =
                color.Matrix == ColorMatrix.Unspecified ? null : Formats.ToFFmpeg(color.Matrix),
            CodecOptions = setup.Options,
        };
    }
}
