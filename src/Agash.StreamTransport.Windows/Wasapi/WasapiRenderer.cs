using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.Wasapi;

/// <summary>Plays into an output device: each period, the room in the device's buffer is filled.</summary>
internal sealed class WasapiRenderer : IDisposable
{
    private readonly WasapiClient _client;
    private readonly ComPtr<IAudioRenderClient> _render;

    /// <summary>Initializes a new instance of the <see cref="WasapiRenderer"/> class: a stream into an output device.</summary>
    /// <param name="deviceId">The device; null for the default output.</param>
    public WasapiRenderer(string? deviceId = null)
    {
        _client = new WasapiClient(WasapiEndpoint.DefaultOutput, deviceId);
        try
        {
            _render = _client.Service<IAudioRenderClient>();
        }
        catch
        {
            _client.Dispose();
            throw;
        }
    }

    /// <summary>Fills samples, interleaved, with what plays next.</summary>
    /// <param name="samples">The samples.</param>
    public delegate void Source(Span<float> samples);

    /// <summary>Gets set by the device each period: there is room to fill.</summary>
    public WaitHandle Ready => _client.Ready;

    /// <summary>Gets how long audio takes to the speaker.</summary>
    public TimeSpan Latency => _client.Latency;

    /// <summary>Starts the device; what was filled in before plays first.</summary>
    public void Start() => _client.Start();

    /// <summary>Fills the room in the device's buffer.</summary>
    /// <param name="source">Writes the samples; null for silence.</param>
    public void Fill(Source? source)
    {
        uint frames = _client.Room;
        if (frames == 0)
        {
            return;
        }

        // SAFETY: the device lends the frames asked for until they are released.
        unsafe
        {
            byte* data;
            _render.Object.GetBuffer(frames, &data);
            source?.Invoke(new Span<float>(data, (int)frames * WasapiClient.Format.Channels));
            _render.Object.ReleaseBuffer(
                frames,
                source is null ? (uint)AUDCLNT_BUFFERFLAGS.AUDCLNT_BUFFERFLAGS_SILENT : 0
            );
        }
    }

    public void Dispose()
    {
        _render.Dispose();
        _client.Dispose();
    }
}
