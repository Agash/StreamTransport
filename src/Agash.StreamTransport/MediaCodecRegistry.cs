using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport;

/// <summary>
/// The encoder, decoder and processor factories a host registered, chosen by what they can do and then
/// by rank. A factory that fails to make what it said it could is logged and the next one is tried, so a
/// driver that refuses at runtime falls back to the next backend.
/// </summary>
/// <param name="videoEncoders">Video encoder factories.</param>
/// <param name="videoDecoders">Video decoder factories.</param>
/// <param name="videoProcessors">Video processor factories.</param>
/// <param name="audioEncoders">Audio encoder factories.</param>
/// <param name="audioDecoders">Audio decoder factories.</param>
/// <param name="logger">The logger.</param>
public sealed partial class MediaCodecRegistry(
    IEnumerable<IVideoEncoderFactory> videoEncoders,
    IEnumerable<IVideoDecoderFactory> videoDecoders,
    IEnumerable<IVideoProcessorFactory> videoProcessors,
    IEnumerable<IAudioEncoderFactory> audioEncoders,
    IEnumerable<IAudioDecoderFactory> audioDecoders,
    ILogger<MediaCodecRegistry>? logger = null
)
{
    // What a decoder of an alpha layer is asked to produce: frames with alpha, in memory.
    private static readonly VideoConstraints _alphaOutput = VideoConstraints.Cpu(
        PixelFormat.Yuva420
    );
    private readonly ImmutableArray<IVideoEncoderFactory> _videoEncoders =
    [
        .. videoEncoders.OrderByDescending(static f => f.Rank),
    ];
    private readonly ImmutableArray<IVideoDecoderFactory> _videoDecoders =
    [
        .. videoDecoders.OrderByDescending(static f => f.Rank),
    ];
    private readonly ImmutableArray<IVideoProcessorFactory> _videoProcessors =
    [
        .. videoProcessors.OrderByDescending(static f => f.Rank),
    ];
    private readonly ImmutableArray<IAudioEncoderFactory> _audioEncoders =
    [
        .. audioEncoders.OrderByDescending(static f => f.Rank),
    ];
    private readonly ImmutableArray<IAudioDecoderFactory> _audioDecoders =
    [
        .. audioDecoders.OrderByDescending(static f => f.Rank),
    ];
    private readonly ILogger<MediaCodecRegistry> _logger = logger
        ?? NullLogger<MediaCodecRegistry>.Instance;

    /// <summary>Whether some registered factory encodes the codec.</summary>
    /// <param name="codec">The codec.</param>
    /// <returns>True when it can be sent.</returns>
    public bool CanEncode(VideoCodecId codec) =>
        _videoEncoders.Any(f => f.SupportedFormats.Any(s => s.Codec == codec));

    /// <summary>Whether some registered factory decodes the codec.</summary>
    /// <param name="codec">The codec.</param>
    /// <returns>True when it can be received.</returns>
    public bool CanDecode(VideoCodecId codec) =>
        _videoDecoders.Any(f => f.SupportedFormats.Any(s => s.Codec == codec));

    /// <summary>Whether some registered factory encodes the codec.</summary>
    /// <param name="codec">The codec.</param>
    /// <returns>True when it can be sent.</returns>
    public bool CanEncode(AudioCodecId codec) =>
        _audioEncoders.Any(f => f.SupportedFormats.Any(s => s.Codec == codec));

    /// <summary>Whether some registered factory decodes the codec.</summary>
    /// <param name="codec">The codec.</param>
    /// <returns>True when it can be received.</returns>
    public bool CanDecode(AudioCodecId codec) =>
        _audioDecoders.Any(f => f.SupportedFormats.Any(s => s.Codec == codec));

    /// <summary>Whether some registered encoder codes the codec's alpha layer.</summary>
    /// <param name="codec">The codec.</param>
    /// <returns>True when alpha can be sent as a layer of it.</returns>
    public bool CanEncodeAlphaLayer(VideoCodecId codec) =>
        Encoders(new VideoCodecFormat(codec), device: null)
            .Any(static e => e.Info.EncodesAlphaLayer);

    /// <summary>Whether some registered decoder decodes the codec's alpha layer.</summary>
    /// <param name="codec">The codec.</param>
    /// <returns>True when alpha sent as a layer of it can be received.</returns>
    public bool CanDecodeAlphaLayer(VideoCodecId codec) =>
        _videoDecoders.Any(factory =>
            factory.QueryCapabilities(new VideoCodecFormat(codec), _alphaOutput)
                is { DecodesAlphaLayer: true }
        );

    /// <summary>What the best encoder for a format would take, without making one.</summary>
    /// <param name="format">The codec format.</param>
    /// <param name="device">The GPU the frames will be on; null for any.</param>
    /// <param name="refused">Implementations to pass over, by name: ones that failed in use.</param>
    /// <param name="alpha">How alpha travels; <see cref="AlphaLayout.Layer"/> takes only encoders of the alpha layer.</param>
    /// <returns>The best encoder's information, or null when nothing encodes the format.</returns>
    public VideoEncoderInfo? QueryVideoEncoder(
        VideoCodecFormat format,
        GpuIdentity? device,
        IReadOnlySet<string>? refused = null,
        AlphaLayout alpha = AlphaLayout.None
    )
    {
        foreach ((IVideoEncoderFactory _, VideoEncoderInfo info) in Encoders(format, device))
        {
            if (
                refused?.Contains(info.ImplementationName) != true
                && (alpha != AlphaLayout.Layer || info.EncodesAlphaLayer)
            )
            {
                return info;
            }
        }

        return null;
    }

    /// <summary>Makes the best encoder that opens for a configuration.</summary>
    /// <param name="configuration">How to set it up.</param>
    /// <param name="device">The GPU the frames are on; null for any.</param>
    /// <param name="encoder">The encoder when one opened.</param>
    /// <param name="refused">Implementations to pass over, by name: ones that failed in use.</param>
    /// <returns>True when an encoder opened.</returns>
    public bool TryCreateVideoEncoder(
        VideoEncoderConfiguration configuration,
        GpuIdentity? device,
        [NotNullWhen(true)] out IVideoEncoder? encoder,
        IReadOnlySet<string>? refused = null
    )
    {
        ArgumentNullException.ThrowIfNull(configuration);
        foreach (
            (IVideoEncoderFactory factory, VideoEncoderInfo info) in Encoders(
                configuration.Format,
                device
            )
        )
        {
            if (
                refused?.Contains(info.ImplementationName) == true
                || (configuration.Alpha == AlphaLayout.Layer && !info.EncodesAlphaLayer)
            )
            {
                continue;
            }

            try
            {
                encoder = factory.Create(configuration, device);
                LogVideoEncoder(
                    info.ImplementationName,
                    configuration.Format.Codec,
                    configuration.Size
                );
                return true;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                LogVideoEncoderFailed(
                    exception,
                    info.ImplementationName,
                    configuration.Format.Codec
                );
            }
        }

        encoder = null;
        return false;
    }

    /// <summary>Makes the best decoder that opens for a format and what its consumer accepts.</summary>
    /// <param name="format">The codec format.</param>
    /// <param name="output">What the consumer of decoded frames accepts.</param>
    /// <param name="decoder">The decoder when one opened.</param>
    /// <param name="alpha">How alpha travels; <see cref="AlphaLayout.Layer"/> takes only decoders of the alpha layer.</param>
    /// <returns>True when a decoder opened.</returns>
    public bool TryCreateVideoDecoder(
        VideoCodecFormat format,
        VideoConstraints output,
        [NotNullWhen(true)] out IVideoDecoder? decoder,
        AlphaLayout alpha = AlphaLayout.None
    )
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(output);

        // The consumer's storages are tried in its order before the factories' ranks: a GPU decoder that
        // hands over shared buffers beats a higher-ranked one that copies to memory, so frames stay on the
        // GPU whenever any decoder can keep them there.
        foreach (VideoStorageKind storage in output.Storages)
        {
            VideoConstraints narrowed = output with { Storages = [storage] };
            foreach (IVideoDecoderFactory factory in _videoDecoders)
            {
                if (
                    factory.QueryCapabilities(format, narrowed) is not { } info
                    || (alpha == AlphaLayout.Layer && !info.DecodesAlphaLayer)
                )
                {
                    continue;
                }

                try
                {
                    decoder = factory.Create(format, narrowed);
                    LogVideoDecoder(info.ImplementationName, format.Codec);
                    return true;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    LogVideoDecoderFailed(exception, info.ImplementationName, format.Codec);
                }
            }
        }

        decoder = null;
        return false;
    }

    /// <summary>What the best processor would make of a stream, without making one.</summary>
    /// <param name="input">The frames it is fed.</param>
    /// <param name="processing">What is asked of it.</param>
    /// <returns>The best processor's information, or null when no single one does it.</returns>
    public VideoProcessorInfo? QueryVideoProcessor(
        VideoStreamDescription input,
        VideoProcessing processing
    )
    {
        ArgumentNullException.ThrowIfNull(processing);
        foreach (IVideoProcessorFactory factory in _videoProcessors)
        {
            if (factory.QueryCapabilities(input, processing) is { } info)
            {
                return info;
            }
        }

        return null;
    }

    /// <summary>Makes the best processor that opens for a stream and a request.</summary>
    /// <param name="input">The frames it will be fed.</param>
    /// <param name="processing">What to turn them into.</param>
    /// <param name="processor">The processor when one opened.</param>
    /// <returns>True when a processor opened.</returns>
    public bool TryCreateVideoProcessor(
        VideoStreamDescription input,
        VideoProcessing processing,
        [NotNullWhen(true)] out IVideoProcessor? processor
    )
    {
        ArgumentNullException.ThrowIfNull(processing);
        foreach (IVideoProcessorFactory factory in _videoProcessors)
        {
            if (factory.QueryCapabilities(input, processing) is not { } info)
            {
                continue;
            }

            try
            {
                processor = factory.Create(input, processing);
                LogVideoProcessor(info.ImplementationName, input, info.Output);
                return true;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                LogVideoProcessorFailed(exception, info.ImplementationName, input);
            }
        }

        // No one processor does it: two. A GPU packs alpha from RGB, so a picture of its own in another
        // format, which is an opaque one, becomes RGB there first.
        if (processing.Alpha.IsPacked() && input.Storage != VideoStorageKind.Cpu)
        {
            VideoConstraints there = new([input.Storage], [PixelFormat.Bgra], input.Device);
            if (TryChain(input, new VideoProcessing(there), processing, out processor))
            {
                return true;
            }
        }

        // Otherwise through a picture in memory. The first converts (and packs or unpacks alpha) to a
        // format the second takes on to the output: a software decoder's frames reaching a GPU sink are
        // converted in memory and uploaded.
        // Packed alpha is taken apart at the size it came in, so scaling is left to the second.
        bool unpacks =
            processing.Alpha is AlphaLayout.UnpackSideBySide or AlphaLayout.UnpackStacked;
        VideoProcessing onward = new(
            processing.Output,
            Size: unpacks ? processing.Size : null,
            Color: processing.Color
        );
        foreach (
            PixelFormat between in (PixelFormat[])
                [PixelFormat.Bgra, PixelFormat.Rgba, PixelFormat.Nv12]
        )
        {
            VideoProcessing first = processing with
            {
                Output = VideoConstraints.Cpu(between),
                Size = unpacks ? null : processing.Size,
            };
            if (TryChain(input, first, onward, out processor))
            {
                return true;
            }
        }

        processor = null;
        return false;
    }

    /// <summary>What the best audio encoder for a format would take, without making one.</summary>
    /// <param name="format">The codec format.</param>
    /// <returns>The encoder's information, or null when nothing encodes the format.</returns>
    public AudioEncoderInfo? QueryAudioEncoder(AudioCodecFormat format)
    {
        foreach (IAudioEncoderFactory factory in _audioEncoders)
        {
            if (factory.QueryCapabilities(format) is { } info)
            {
                return info;
            }
        }

        return null;
    }

    /// <summary>Makes the best audio encoder that opens for a configuration.</summary>
    /// <param name="configuration">How to set it up.</param>
    /// <param name="encoder">The encoder when one opened.</param>
    /// <returns>True when an encoder opened.</returns>
    public bool TryCreateAudioEncoder(
        AudioEncoderConfiguration configuration,
        [NotNullWhen(true)] out IAudioEncoder? encoder
    )
    {
        ArgumentNullException.ThrowIfNull(configuration);
        foreach (IAudioEncoderFactory factory in _audioEncoders)
        {
            if (factory.QueryCapabilities(configuration.Format) is not { } info)
            {
                continue;
            }

            try
            {
                encoder = factory.Create(configuration);
                LogAudioEncoder(info.ImplementationName, configuration.Format.Codec);
                return true;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                LogAudioEncoderFailed(
                    exception,
                    info.ImplementationName,
                    configuration.Format.Codec
                );
            }
        }

        encoder = null;
        return false;
    }

    /// <summary>Makes the best audio decoder that opens for a format.</summary>
    /// <param name="format">The codec format.</param>
    /// <param name="decoder">The decoder when one opened.</param>
    /// <returns>True when a decoder opened.</returns>
    public bool TryCreateAudioDecoder(
        AudioCodecFormat format,
        [NotNullWhen(true)] out IAudioDecoder? decoder
    )
    {
        ArgumentNullException.ThrowIfNull(format);
        foreach (IAudioDecoderFactory factory in _audioDecoders)
        {
            if (factory.QueryCapabilities(format) is not { } info)
            {
                continue;
            }

            try
            {
                decoder = factory.Create(format);
                LogAudioDecoder(info.ImplementationName, format.Codec);
                return true;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                LogAudioDecoderFailed(exception, info.ImplementationName, format.Codec);
            }
        }

        decoder = null;
        return false;
    }

    // Two processors in a row, when one of each does its part.
    private bool TryChain(
        VideoStreamDescription input,
        VideoProcessing first,
        VideoProcessing second,
        [NotNullWhen(true)] out IVideoProcessor? processor
    )
    {
        processor = null;
        if (
            QueryVideoProcessor(input, first) is not { } head
            || QueryVideoProcessor(head.Output, second) is null
            || !TryCreateVideoProcessor(input, first, out IVideoProcessor? converter)
        )
        {
            return false;
        }

        if (!TryCreateVideoProcessor(head.Output, second, out IVideoProcessor? onward))
        {
            converter.Dispose();
            return false;
        }

        processor = new ChainedVideoProcessor(converter, onward);
        return true;
    }

    // The encoders for a format, best first: those that take frames on the GPU ahead of those that take
    // only system memory, so a GPU source's frames stay on the GPU whenever an encoder can take them; then
    // those that change rate while running, since one that cannot is reopened at each change of the
    // congestion controller's target, which stalls it for tens of milliseconds, forces a keyframe and
    // drops frames; and by rank within each.
    // ! Factories without an answer are filtered out.
    private IEnumerable<(IVideoEncoderFactory Factory, VideoEncoderInfo Info)> Encoders(
        VideoCodecFormat format,
        GpuIdentity? device
    ) =>
        // A factory's first answer opens encoders to find out (hundreds of milliseconds to seconds each,
        // for each driver stack), so the factories are asked at once; each caches its answer.
        _videoEncoders
            .AsParallel()
            .AsOrdered()
            .WithDegreeOfParallelism(Math.Max(1, _videoEncoders.Length))
            .Select(factory => (Factory: factory, Info: factory.QueryCapabilities(format, device)))
            .ToArray()
            .Where(static e => e.Info is not null)
            .Select(static e => (e.Factory, Info: e.Info!))
            .OrderBy(static e =>
                e.Info.Input.Storages.Any(static s => s != VideoStorageKind.Cpu) ? 0 : 1
            )
            .ThenByDescending(static e => e.Info.RateChange);

    [LoggerMessage(2000, LogLevel.Information, "Encoding {Codec} at {Size} with {Implementation}.")]
    private partial void LogVideoEncoder(string implementation, VideoCodecId codec, VideoSize size);

    [LoggerMessage(
        2001,
        LogLevel.Warning,
        "{Implementation} could not encode {Codec}; trying the next encoder."
    )]
    private partial void LogVideoEncoderFailed(
        Exception exception,
        string implementation,
        VideoCodecId codec
    );

    [LoggerMessage(2002, LogLevel.Information, "Decoding {Codec} with {Implementation}.")]
    private partial void LogVideoDecoder(string implementation, VideoCodecId codec);

    [LoggerMessage(
        2003,
        LogLevel.Warning,
        "{Implementation} could not decode {Codec}; trying the next decoder."
    )]
    private partial void LogVideoDecoderFailed(
        Exception exception,
        string implementation,
        VideoCodecId codec
    );

    [LoggerMessage(
        2004,
        LogLevel.Information,
        "Processing {Input} to {Output} with {Implementation}."
    )]
    private partial void LogVideoProcessor(
        string implementation,
        VideoStreamDescription input,
        VideoStreamDescription output
    );

    [LoggerMessage(
        2005,
        LogLevel.Warning,
        "{Implementation} could not process {Input}; trying the next processor."
    )]
    private partial void LogVideoProcessorFailed(
        Exception exception,
        string implementation,
        VideoStreamDescription input
    );

    [LoggerMessage(2006, LogLevel.Information, "Encoding {Codec} audio with {Implementation}.")]
    private partial void LogAudioEncoder(string implementation, AudioCodecId codec);

    [LoggerMessage(
        2007,
        LogLevel.Warning,
        "{Implementation} could not encode {Codec} audio; trying the next encoder."
    )]
    private partial void LogAudioEncoderFailed(
        Exception exception,
        string implementation,
        AudioCodecId codec
    );

    [LoggerMessage(2008, LogLevel.Information, "Decoding {Codec} audio with {Implementation}.")]
    private partial void LogAudioDecoder(string implementation, AudioCodecId codec);

    [LoggerMessage(
        2009,
        LogLevel.Warning,
        "{Implementation} could not decode {Codec} audio; trying the next decoder."
    )]
    private partial void LogAudioDecoderFailed(
        Exception exception,
        string implementation,
        AudioCodecId codec
    );
}
