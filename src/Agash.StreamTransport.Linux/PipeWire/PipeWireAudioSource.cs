using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PipeWire.NET;
using PipeWire.NET.Graph;
using PipeWire.NET.Media;
using AudioFormat = Agash.StreamTransport.Media.AudioFormat;
using AudioFrame = Agash.StreamTransport.Media.AudioFrame;
using PipeWireAudioFrame = PipeWire.NET.Media.AudioFrame;

namespace Agash.StreamTransport.Linux.PipeWire;

/// <summary>
/// Audio from a PipeWire node: the default input, a named device, or another application's output. The
/// graph converts it to 48 kHz stereo float. Each frame is stamped with when its first sample was
/// captured: the graph cycle it was queued in, less the delay the stream reports from the source. One
/// stream serves every connected consumer and runs while any is connected.
/// </summary>
public sealed partial class PipeWireAudioSource : IAudioSource, IDisposable
{
    private readonly PipeWireContext _context;
    private readonly PipeWireAudioOptions _options;
    private readonly ILogger _logger;
    private readonly AudioConsumers _consumers;
    private PipeWireAudioCapture? _capture;

    /// <summary>Initializes a new instance of the <see cref="PipeWireAudioSource"/> class: a source on a PipeWire node.</summary>
    /// <param name="context">A started connection to the daemon.</param>
    /// <param name="options">What to capture; defaults when null.</param>
    /// <param name="loggerFactory">Where the source logs.</param>
    public PipeWireAudioSource(
        PipeWireContext context,
        PipeWireAudioOptions? options = null,
        ILoggerFactory? loggerFactory = null
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _options = options ?? new PipeWireAudioOptions();
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<PipeWireAudioSource>();
        _consumers = new AudioConsumers(Run, LogConsumerFailed);
    }

    /// <summary>Gets the format every source and sink here uses.</summary>
    public static AudioFormat Transport { get; } = new(SampleFormat.F32, 48_000, 2);

    /// <inheritdoc/>
    public AudioFormat Format => Transport;

    /// <summary>Gets the capture's node id once the daemon has assigned one.</summary>
    public uint? NodeId => _capture?.NodeId;

    /// <inheritdoc/>
    public IDisposable Connect(IAudioFrameConsumer consumer) => _consumers.Connect(consumer);

    /// <summary>Stops capturing and disconnects every consumer.</summary>
    public void Dispose() => _consumers.Dispose();

    [SuppressMessage(
        "Design",
        "MA0045",
        Justification = "Stopping waits for the graph's thread, and this runs where a source or sink is stopped, which is synchronous."
    )]
    private void Run(bool connected)
    {
        if (connected)
        {
            _capture ??= Start();
        }
        else
        {
            _capture?.Dispose();
            _capture = null;
        }
    }

    [SuppressMessage(
        "Design",
        "MA0045",
        Justification = "Stopping waits for the graph's thread, and this runs where a source or sink is stopped, which is synchronous."
    )]
    private PipeWireAudioCapture Start()
    {
        PipeWireAudioCapture capture = new(_context, _options.NodeName)
        {
            ExtraProperties = _options.CaptureOutput
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [PipeWireKeys.StreamCaptureSink] = "true",
                }
                : null,
        };
        capture.FrameReady += Deliver;

        try
        {
            capture.Connect(
                new PipeWireTarget(_options.TargetNodeId, _options.TargetObject),
                new AudioCaptureOptions
                {
                    SampleRate = Transport.SampleRate,
                    Channels = Transport.Channels,
                    Format = AudioSampleFormat.F32Le,
                    AutoConnect = _options.AutoConnect,
                }
            );
        }
        catch
        {
            capture.Dispose();
            throw;
        }

        return capture;
    }

    // Runs on the PipeWire loop thread; the samples are the daemon's buffer, read in place.
    private void Deliver(object? sender, PipeWireAudioFrame frame)
    {
        if (
            frame.Format != AudioSampleFormat.F32Le
            || frame.SampleRate != Transport.SampleRate
            || frame.Channels != Transport.Channels
        )
        {
            LogUnexpectedFormat(frame.Format, frame.SampleRate, frame.Channels);
            return;
        }

        MediaTime captured = frame.Timing.QueuedTime is { } queued
            ? MediaTime.Zero + (queued - frame.Timing.Delay)
            : MediaClock.System.Now;
        AudioFrame audio = new(frame.Samples, Transport, MediaTimestamp.Captured(captured));
        _consumers.OnFrame(in audio);
    }

    [LoggerMessage(
        2520,
        LogLevel.Warning,
        "PipeWire delivered {Format} at {Rate} Hz, {Channels} channels, where 48 kHz stereo float was asked for; the audio was dropped."
    )]
    private partial void LogUnexpectedFormat(AudioSampleFormat format, int rate, int channels);

    [LoggerMessage(2521, LogLevel.Warning, "A consumer failed to take PipeWire audio.")]
    private partial void LogConsumerFailed(Exception exception);
}
