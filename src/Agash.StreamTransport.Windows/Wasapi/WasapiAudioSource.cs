using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.Windows.Wasapi;

/// <summary>
/// Audio from a WASAPI endpoint: the default capture device, or what the default output plays
/// (loopback). Audio arrives as 48 kHz stereo float, converted by WASAPI from the device's format, and
/// each frame carries the time WASAPI reports for its first sample, on the media clock: when a
/// microphone captured it, or for loopback when it plays at the output device, which lies up to the
/// output buffer ahead. One capture thread serves every connected consumer and runs while any is
/// connected. WASAPI hands loopback nothing while the output is idle, so the source plays silence into
/// the output for as long as it captures it: audio keeps arriving, silent, instead of stopping.
/// </summary>
public sealed partial class WasapiAudioSource : IAudioSource, IDisposable
{
    private readonly WasapiEndpoint _endpoint;
    private readonly ILogger _logger;
    private readonly AudioConsumers _consumers;
    private Capture? _capture;

    /// <summary>Initializes a new instance of the <see cref="WasapiAudioSource"/> class: a source on an endpoint.</summary>
    /// <param name="endpoint">The capture device, or an output to capture as it plays.</param>
    /// <param name="loggerFactory">Where the source logs.</param>
    public WasapiAudioSource(
        WasapiEndpoint endpoint = WasapiEndpoint.DefaultCapture,
        ILoggerFactory? loggerFactory = null
    )
    {
        if (endpoint == WasapiEndpoint.DefaultOutput)
        {
            throw new ArgumentOutOfRangeException(
                nameof(endpoint),
                endpoint,
                "An output is captured through its loopback."
            );
        }

        _endpoint = endpoint;
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<WasapiAudioSource>();
        _consumers = new AudioConsumers(Run, LogConsumerFailed);
    }

    /// <inheritdoc/>
    public AudioFormat Format => WasapiClient.Format;

    /// <inheritdoc/>
    public IDisposable Connect(IAudioFrameConsumer consumer) => _consumers.Connect(consumer);

    /// <summary>Stops capturing and disconnects every consumer.</summary>
    public void Dispose() => _consumers.Dispose();

    private void Run(bool connected)
    {
        // A capture whose device went away has ended; the next consumer tries the device there is now.
        if (_capture is { } running && (!connected || running.HasEnded))
        {
            _capture = null;
            running.Dispose();
        }

        if (connected)
        {
            _capture ??= new Capture(this);
        }
    }

    [LoggerMessage(2320, LogLevel.Information, "Capturing audio from {Endpoint}.")]
    private partial void LogCapturing(WasapiEndpoint endpoint);

    [LoggerMessage(2321, LogLevel.Error, "Capturing audio from {Endpoint} stopped with an error.")]
    private partial void LogCaptureFailed(Exception exception, WasapiEndpoint endpoint);

    [LoggerMessage(2322, LogLevel.Warning, "A consumer failed to take captured audio.")]
    private partial void LogConsumerFailed(Exception exception);

    [LoggerMessage(
        2323,
        LogLevel.Error,
        "Windows denied access to {Endpoint}. Allow desktop apps to use the microphone under Privacy & security, and answer any consent prompt."
    )]
    private partial void LogCaptureDenied(Exception exception, WasapiEndpoint endpoint);

    // The capture thread.
    private sealed class Capture : IDisposable
    {
        private readonly WasapiAudioSource _source;
        private readonly ManualResetEvent _stop = new(initialState: false);
        private readonly Thread _thread;

        public Capture(WasapiAudioSource source)
        {
            _source = source;
            _thread = new Thread(Run) { IsBackground = true, Name = "WASAPI capture" };
            _thread.Start();
        }

        public bool HasEnded => !_thread.IsAlive;

        public void Dispose()
        {
            _ = _stop.Set();
            _thread.Join();
            _stop.Dispose();
        }

        private void Run()
        {
            try
            {
                using var priority = ProAudioThread.Enter();
                using WasapiCapture capture = new(_source._endpoint);

                // Silence played into the output mixes in unheard, and loopback capture of it keeps delivering.
                using WasapiRenderer? silence =
                    _source._endpoint == WasapiEndpoint.DefaultOutputLoopback
                        ? new WasapiRenderer()
                        : null;
                silence?.Fill(source: null);
                silence?.Start();
                capture.Start();
                _source.LogCapturing(_source._endpoint);
                WaitHandle[] waits = silence is null
                    ? [capture.Ready, _stop]
                    : [capture.Ready, _stop, silence.Ready];
                for (int woken; (woken = WaitHandle.WaitAny(waits)) != 1; )
                {
                    if (woken == 0)
                    {
                        capture.Drain(_source._consumers);
                    }
                    else
                    {
                        silence?.Fill(source: null);
                    }
                }
            }
            catch (UnauthorizedAccessException exception)
            {
                // Windows privacy settings, or a consent prompt nobody answered, keep the device closed.
                _source.LogCaptureDenied(exception, _source._endpoint);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The device went away or refused the stream; the consumers stop getting audio.
                _source.LogCaptureFailed(exception, _source._endpoint);
            }
        }
    }
}
