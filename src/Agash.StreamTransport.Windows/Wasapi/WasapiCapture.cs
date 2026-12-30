using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.Wasapi;

/// <summary>Takes the packets a capture device, or an output's loopback, has ready.</summary>
internal sealed class WasapiCapture : IDisposable
{
    private readonly WasapiClient _client;
    private readonly ComPtr<IAudioCaptureClient> _capture;

    // Zeros for a packet WASAPI flags silent, grown to the largest such packet, never written.
    private byte[] _silence = [];

    /// <summary>Initializes a new instance of the <see cref="WasapiCapture"/> class: a stream from a device.</summary>
    /// <param name="endpoint">Which device.</param>
    public WasapiCapture(WasapiEndpoint endpoint)
    {
        _client = new WasapiClient(endpoint);
        try
        {
            _capture = _client.Service<IAudioCaptureClient>();
        }
        catch
        {
            _client.Dispose();
            throw;
        }
    }

    /// <summary>Gets set by the device each period: there are packets to take.</summary>
    public WaitHandle Ready => _client.Ready;

    /// <summary>Starts the device.</summary>
    public void Start() => _client.Start();

    /// <summary>Hands on every packet the device has ready.</summary>
    /// <param name="consumer">Who takes them.</param>
    public void Drain(IAudioFrameConsumer consumer)
    {
        // SAFETY: the calls fill in the numbers, and the device lends a packet until it is released.
        unsafe
        {
            for (uint next = Next(); next != 0; next = Next())
            {
                byte* data;
                uint frames;
                uint flags;
                ulong position;
                ulong time;
                _capture.Object.GetBuffer(&data, &frames, &flags, &position, &time);
                try
                {
                    int bytes = (int)frames * WasapiClient.Format.BytesPerFrame;
                    var stated = (AUDCLNT_BUFFERFLAGS)flags;
                    AudioFrame frame = new(
                        stated.HasFlag(AUDCLNT_BUFFERFLAGS.AUDCLNT_BUFFERFLAGS_SILENT)
                            ? Silence(bytes)
                            : new ReadOnlySpan<byte>(data, bytes),
                        WasapiClient.Format,
                        Timestamp(stated, time)
                    );
                    consumer.OnFrame(in frame);
                }
                finally
                {
                    _capture.Object.ReleaseBuffer(frames);
                }
            }
        }
    }

    public void Dispose()
    {
        _capture.Dispose();
        _client.Dispose();
    }

    // WASAPI states the time in 100 ns units of the performance counter, which is the system media clock's
    // source, and flags a time it could not read.
    private static MediaTimestamp Timestamp(AUDCLNT_BUFFERFLAGS flags, ulong time) =>
        flags.HasFlag(AUDCLNT_BUFFERFLAGS.AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR)
            ? MediaTimestamp.Observed(MediaClock.System.Now)
            : MediaTimestamp.Captured(new MediaTime((long)time * 100));

    private uint Next()
    {
        uint frames;

        // SAFETY: the call fills in the number.
        unsafe
        {
            _capture.Object.GetNextPacketSize(&frames);
        }

        return frames;
    }

    private ReadOnlySpan<byte> Silence(int bytes)
    {
        if (_silence.Length < bytes)
        {
            _silence = new byte[bytes];
        }

        return _silence.AsSpan(0, bytes);
    }
}
