using Agash.StreamTransport.Audio;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.Windows.Wasapi;

/// <summary>
/// Plays audio on the default output device through WASAPI. It takes 48 kHz stereo float, which WASAPI
/// converts to the device's format. Audio waits in a short buffer for the device; when the device runs
/// dry it plays silence, and when audio arrives faster than it plays the oldest is dropped, so output
/// stays near real time.
/// </summary>
public sealed partial class WasapiAudioSink : IAudioSink, IDisposable
{
    // Two hundred milliseconds of stereo: jitter the playout buffer did not absorb.
    private const int BufferedSamples = 48_000 / 5 * 2;

    private readonly FloatRing _ring = new(BufferedSamples);
    private readonly ILogger _logger;
    private readonly ManualResetEvent _stop = new(initialState: false);
    private readonly TaskCompletionSource<TimeSpan> _started = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly Thread _thread;
    private readonly string? _deviceId;
    private int _disposed;

    /// <summary>Initializes a new instance of the <see cref="WasapiAudioSink"/> class: a sink on an output device.</summary>
    /// <param name="loggerFactory">Where the sink logs.</param>
    /// <param name="deviceId">The device, as <see cref="WasapiAudioOutputProvider"/> lists it; the default when null.</param>
    public WasapiAudioSink(ILoggerFactory? loggerFactory = null, string? deviceId = null)
    {
        _deviceId = deviceId;
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<WasapiAudioSink>();
        _thread = new Thread(Run) { IsBackground = true, Name = "WASAPI render" };
        _thread.Start();
    }

    /// <inheritdoc/>
    public AudioConstraints Constraints { get; } = new([48_000], [SampleFormat.F32], 2);

    /// <summary>
    /// Gets how long audio takes from this sink to the speaker, once the device has started: what a session's
    /// audio output offset is measured against.
    /// </summary>
    public TimeSpan? OutputLatency { get; private set; }

    /// <summary>Gets a task that completes once the device has started and faults when there is no output device.</summary>
    public Task Started => _started.Task;

    /// <inheritdoc/>
    public void OnFrame(in AudioFrame frame)
    {
        if (frame.Format != WasapiClient.Format)
        {
            throw new ArgumentException(
                $"The sink takes {WasapiClient.Format}; the audio is {frame.Format}.",
                nameof(frame)
            );
        }

        _ring.Write(frame.Floats);
    }

    /// <summary>Stops playing and releases the device.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _ = _stop.Set();
            _thread.Join();
            _stop.Dispose();
        }
    }

    private void Run()
    {
        try
        {
            using var priority = ProAudioThread.Enter();
            using WasapiRenderer renderer = new(_deviceId);

            // One delegate for every period of the device.
            WasapiRenderer.Source next = Next;
            renderer.Fill(next);
            renderer.Start();
            TimeSpan latency = renderer.Latency;
            OutputLatency = latency;
            _ = _started.TrySetResult(latency);
            WaitHandle[] waits = [renderer.Ready, _stop];
            while (WaitHandle.WaitAny(waits) == 0)
            {
                renderer.Fill(next);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The device went away or refused the stream; audio stops playing.
            LogRenderFailed(exception);
            _ = _started.TrySetException(exception);
        }
    }

    // Queued audio first, then silence.
    private void Next(Span<float> samples) => samples[_ring.Read(samples)..].Clear();

    [LoggerMessage(2330, LogLevel.Error, "Playing audio stopped with an error.")]
    private partial void LogRenderFailed(Exception exception);
}
