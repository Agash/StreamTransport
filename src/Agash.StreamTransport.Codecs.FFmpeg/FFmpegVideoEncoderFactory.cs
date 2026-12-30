using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.Metrics;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// Makes FFmpeg video encoders of one <see cref="EncoderBackend"/>. Whether the backend works on a GPU
/// is found out by opening a small encoder and encoding a frame through it, once per encoder and GPU;
/// a backend whose encoder is in the FFmpeg build but whose hardware, driver or codec support is
/// missing reports no capabilities.
/// </summary>
public sealed class FFmpegVideoEncoderFactory : IVideoEncoderFactory
{
    private static readonly ConcurrentDictionary<
        (string Encoder, string Adapter),
        EncoderAbilities?
    > _probes = new();

    private readonly BackendSpec _spec;
    private readonly FFmpegCodecOptions _options;
    private readonly ILoggerFactory _loggerFactory;
    private readonly TimeProvider _time;
    private readonly FFmpegCodecMetrics _metrics;
    private readonly AlphaLayerCeiling _alphaCeiling;

    /// <summary>Initializes a new instance of the <see cref="FFmpegVideoEncoderFactory"/> class: a factory for one backend.</summary>
    /// <param name="backend">The backend.</param>
    /// <param name="options">Shared options; defaults when null.</param>
    /// <param name="loggerFactory">Logging; none when null.</param>
    /// <param name="meterFactory">
    /// Where the metrics' meter comes from (<see cref="FFmpegCodecDiagnostics.MeterName"/>); one meter shared
    /// by every factory made without one when null.
    /// </param>
    /// <param name="timeProvider">The clock encoder opens are timed on; the system's when null.</param>
    public FFmpegVideoEncoderFactory(
        EncoderBackend backend,
        FFmpegCodecOptions? options = null,
        ILoggerFactory? loggerFactory = null,
        IMeterFactory? meterFactory = null,
        TimeProvider? timeProvider = null
    )
        : this(backend, options, loggerFactory, meterFactory, timeProvider, new AlphaLayerCeiling())
    { }

    internal FFmpegVideoEncoderFactory(
        EncoderBackend backend,
        FFmpegCodecOptions? options,
        ILoggerFactory? loggerFactory,
        IMeterFactory? meterFactory,
        TimeProvider? timeProvider,
        AlphaLayerCeiling alphaCeiling
    )
    {
        _alphaCeiling = alphaCeiling;
        _spec = BackendCatalog.Get(backend);
        _options = options ?? new FFmpegCodecOptions();
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _time = timeProvider ?? TimeProvider.System;
        _metrics = FFmpegCodecMetrics.For(meterFactory);
    }

    /// <summary>Gets the backend.</summary>
    public EncoderBackend Backend => _spec.Backend;

    /// <inheritdoc/>
    public int Rank => _spec.Rank;

    /// <summary>Gets a value indicating whether the backend runs on a GPU or media engine.</summary>
    public bool IsHardwareAccelerated => _spec.IsHardware;

    /// <summary>
    /// Gets the GPU surfaces the backend encodes from without a copy through memory, where its hardware is
    /// present; empty for a backend that takes frames in memory only.
    /// </summary>
    public ImmutableArray<VideoStorageKind> GpuStorages =>
        [.. _spec.GpuStorages.Where(Formats.OnThisPlatform)];

    /// <inheritdoc/>
    /// <remarks>The codecs whose encoder is in the loaded FFmpeg; whether the hardware can run them is
    /// <see cref="QueryCapabilities"/>'s question.</remarks>
    public ImmutableArray<VideoCodecFormat> SupportedFormats
    {
        get
        {
            if (Rank == 0)
            {
                return [];
            }

            ImmutableArray<VideoCodecFormat>.Builder formats =
                ImmutableArray.CreateBuilder<VideoCodecFormat>();
            foreach ((VideoCodecId codec, string encoder) in _spec.Encoders)
            {
                if (FF.Codec.TryFindEncoder(encoder, out _))
                {
                    formats.Add(new VideoCodecFormat(codec));
                }
            }

            return formats.DrainToImmutable();
        }
    }

    /// <summary>A factory for every backend this platform has, most preferred first.</summary>
    /// <param name="options">Shared options; defaults when null.</param>
    /// <returns>The factories.</returns>
    /// <param name="loggerFactory">Logging; none when null.</param>
    /// <param name="meterFactory">Where the metrics' meter comes from; a shared one when null.</param>
    /// <param name="timeProvider">The clock; the system's when null.</param>
    public static ImmutableArray<FFmpegVideoEncoderFactory> CreateAll(
        FFmpegCodecOptions? options = null,
        ILoggerFactory? loggerFactory = null,
        IMeterFactory? meterFactory = null,
        TimeProvider? timeProvider = null
    ) =>
        [
            .. BackendCatalog
                .All.Where(static spec => spec.Rank > 0)
                .OrderByDescending(static spec => spec.Rank)
                .Select(spec => new FFmpegVideoEncoderFactory(
                    spec.Backend,
                    options,
                    loggerFactory,
                    meterFactory,
                    timeProvider
                )),
        ];

    /// <inheritdoc/>
    public VideoEncoderInfo? QueryCapabilities(VideoCodecFormat format, GpuIdentity? device)
    {
        ArgumentNullException.ThrowIfNull(format);
        return Resolve(format, device) is { } resolved ? resolved.Info : null;
    }

    /// <inheritdoc/>
    /// <exception cref="NotSupportedException">The backend cannot encode the format on that GPU.</exception>
    public IVideoEncoder Create(VideoEncoderConfiguration configuration, GpuIdentity? device)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        Resolved resolved = Resolve(configuration.Format, device)
            ?? throw new NotSupportedException(
                $"{_spec.Backend} cannot encode {configuration.Format.Codec} on this machine{(device is null ? "" : " on that GPU")}."
            );
        ImmutableDictionary<string, string> options = _options.For(
            resolved.Codec.Name,
            configuration.Tuning,
            resolved.ProfileOptions
        );
        if (configuration.Alpha == AlphaLayout.Layer)
        {
            options = options.SetItems(
                EncoderSettings.AlphaLayerOptions(resolved.Codec.Name)
                    ?? throw new NotSupportedException(
                        $"{resolved.Codec.Name} does not code an alpha layer."
                    )
            );
        }

        return new FFmpegVideoEncoder(
            new EncoderSetup(
                _spec,
                resolved.Codec,
                configuration,
                resolved.Info,
                resolved.Adapter,
                options,
                resolved.ForcesKeyframes,
                configuration.Alpha == AlphaLayout.Layer ? _alphaCeiling : null
            ),
            _loggerFactory.CreateLogger<FFmpegVideoEncoder>(),
            _metrics,
            _time
        );
    }

    private static bool SupportedHere(VideoStorageKind storage) =>
        storage switch
        {
            VideoStorageKind.D3D12 => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240),
            VideoStorageKind.D3D11 => OperatingSystem.IsWindows(),
            VideoStorageKind.DmaBuf => OperatingSystem.IsLinux(),
            VideoStorageKind.IOSurface => OperatingSystem.IsMacOS(),
            _ => true,
        };

    private Resolved? Resolve(VideoCodecFormat format, GpuIdentity? device)
    {
        if (Rank == 0 || _spec.EncoderFor(format.Codec) is not { } name)
        {
            return null;
        }

        if (!FF.Codec.TryFindEncoder(name, out FF.Codec codec))
        {
            return null;
        }

        FF.GpuAdapter? adapter = null;
        if (_spec.DeviceType is not null)
        {
            adapter = Adapters.For(_spec.Backend, device);
            if (adapter is null && !OperatingSystem.IsMacOS())
            {
                return null;
            }
        }

        string adapterKey = adapter?.ToString() ?? "default";
        EncoderAbilities? probe = _probes.GetOrAdd(
            (name, adapterKey),
            static (_, state) => state.Self.CountedProbe(state.Codec, state.Id, state.Adapter),
            (Self: this, Codec: codec, Id: format.Codec, Adapter: adapter)
        );
        if (probe is null)
        {
            return null;
        }

        // An H.264 stream stays within the profile the receiver declared, or the encoder is not offered;
        // a format that names no profile leaves the encoder's own.
        ImmutableDictionary<string, string> profileOptions = [];
        if (
            format.Codec == VideoCodecId.H264
            && format.Parameters.ContainsKey(H264ProfileLevelId.ParameterName)
        )
        {
            if (
                !H264ProfileLevelId.TryRead(format.Parameters, out H264ProfileLevelId accepted)
                || EncoderSettings.H264ProfileOptions(name, accepted.Profile) is not { } options
                || (
                    accepted.Profile is H264Profile.ConstrainedBaseline or H264Profile.Baseline
                    && !probe.ConstrainedBaseline
                )
            )
            {
                return null;
            }

            profileOptions = options;
        }

        GpuIdentity? identity = adapter is null ? null : Adapters.IdentityOf(adapter);
        ImmutableArray<VideoStorageKind> storages =
        [
            VideoStorageKind.Cpu,
            .. _spec.GpuStorages.Where(static s => SupportedHere(s)),
        ];
        VideoEncoderInfo info = new(
            $"{name} ({_spec.Backend}{(adapter is null ? "" : $", {adapter.Name}")})",
            _spec.IsHardware,
            new VideoConstraints(storages, probe.Formats, identity),
            WidthAlignment: 2,
            HeightAlignment: 2,
            probe.MaximumSize,
            probe.RateChange,
            EncodesAlphaLayer: EncoderSettings.AlphaLayerOptions(name) is not null
        );
        return new Resolved(codec, adapter, info, probe.ForcesKeyframes, profileOptions);
    }

    private EncoderAbilities? CountedProbe(FF.Codec codec, VideoCodecId id, FF.GpuAdapter? adapter)
    {
        EncoderAbilities? probe = new EncoderProbe(_spec, _options, _loggerFactory).Run(
            codec,
            id,
            adapter
        );
        _metrics.Probes.Add(
            1,
            FFmpegCodecMetrics.Codec(codec.Name),
            FFmpegCodecMetrics.Outcome(probe is not null)
        );
        return probe;
    }

    private sealed record Resolved(
        FF.Codec Codec,
        FF.GpuAdapter? Adapter,
        VideoEncoderInfo Info,
        bool ForcesKeyframes,
        ImmutableDictionary<string, string> ProfileOptions
    );
}
