using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.Wasapi;

/// <summary>
/// One shared-mode WASAPI stream in the format StreamTransport's audio uses: 48 kHz, stereo, 32-bit
/// float, which WASAPI converts to and from the device's own mix format. It signals an event each period.
/// </summary>
internal sealed class WasapiClient : IDisposable
{
    public static readonly AudioFormat Format = new(SampleFormat.F32, 48_000, 2);

    // Twenty milliseconds of buffer: the device period of most shared-mode endpoints, twice over.
    private const long BufferDuration = 200_000;

    // SPEAKER_FRONT_LEFT and SPEAKER_FRONT_RIGHT.
    private const uint Stereo = 0x3;

    // KSDATAFORMAT_SUBTYPE_IEEE_FLOAT, from ksmedia.h.
    private static readonly Guid _floatSubFormat = new(
        0x00000003,
        0x0000,
        0x0010,
        0x80,
        0x00,
        0x00,
        0xAA,
        0x00,
        0x38,
        0x9B,
        0x71
    );

    private readonly ComPtr<IAudioClient> _client;
    private readonly AutoResetEvent _ready = new(initialState: false);

    /// <summary>Initializes a new instance of the <see cref="WasapiClient"/> class: a stream on a device.</summary>
    /// <param name="endpoint">Which device.</param>
    /// <param name="deviceId">A device of its own instead of the default; null for the default.</param>
    public WasapiClient(WasapiEndpoint endpoint, string? deviceId = null)
    {
        _client = WasapiDevices.Activate<IAudioClient>(endpoint, deviceId);
        try
        {
            BufferFrames = Initialize(endpoint == WasapiEndpoint.DefaultOutputLoopback);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Gets the endpoint buffer's size in frames.</summary>
    public uint BufferFrames { get; }

    /// <summary>Gets set by the device each period: data to take, or room to fill.</summary>
    public WaitHandle Ready => _ready;

    /// <summary>Gets how long audio takes through the stream: its latency and its buffer.</summary>
    public TimeSpan Latency
    {
        get
        {
            long latency;

            // SAFETY: the call fills in the number.
            unsafe
            {
                _client.Object.GetStreamLatency(&latency);
            }

            return TimeSpan.FromTicks(latency + BufferDuration);
        }
    }

    /// <summary>Gets the frames there is room for in the endpoint buffer.</summary>
    public uint Room
    {
        get
        {
            uint queued;

            // SAFETY: the call fills in the number.
            unsafe
            {
                _client.Object.GetCurrentPadding(&queued);
            }

            return BufferFrames - queued;
        }
    }

    /// <summary>Starts the stream.</summary>
    public void Start()
    {
        // SAFETY: the method takes no pointer.
        unsafe
        {
            _client.Object.Start();
        }
    }

    /// <summary>A service of the stream: its capture or render client.</summary>
    /// <typeparam name="T">The service's interface.</typeparam>
    /// <returns>The service, owned by the caller.</returns>
    public ComPtr<T> Service<T>()
        where T : unmanaged
    {
        T* service;

        // SAFETY: the call returns the service with a reference.
        unsafe
        {
            _client.Object.GetService(ComPtr<T>.Id, (void**)&service);
            return new ComPtr<T>(service);
        }
    }

    public void Dispose()
    {
        // SAFETY: the method takes no pointer. A device that went away has stopped already.
        _ = unsafe(_client.Object.Stop());
        _client.Dispose();
        _ready.Dispose();
    }

    private uint Initialize(bool loopback)
    {
        WAVEFORMATEXTENSIBLE format = new()
        {
            Format = new WAVEFORMATEX
            {
                wFormatTag = NativeMethods.WAVE_FORMAT_EXTENSIBLE,
                nChannels = (ushort)Format.Channels,
                nSamplesPerSec = (uint)Format.SampleRate,
                wBitsPerSample = 32,
                nBlockAlign = (ushort)Format.BytesPerFrame,
                nAvgBytesPerSec = (uint)(Format.SampleRate * Format.BytesPerFrame),
                cbSize = (ushort)(sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX)),
            },
            dwChannelMask = Stereo,
            SubFormat = _floatSubFormat,
        };
        format.Samples.wValidBitsPerSample = 32;
        const uint Converted =
            NativeMethods.AUDCLNT_STREAMFLAGS_EVENTCALLBACK
            | NativeMethods.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM
            | NativeMethods.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
        uint frames;

        // SAFETY: the format is read during the call; the event lives until the stream has been released.
        unsafe
        {
            _client.Object.Initialize(
                AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED,
                loopback ? Converted | NativeMethods.AUDCLNT_STREAMFLAGS_LOOPBACK : Converted,
                BufferDuration,
                0,
                &format.Format,
                AudioSessionGuid: null
            );
            _client.Object.GetBufferSize(&frames);
            _client.Object.SetEventHandle(_ready.SafeWaitHandle.DangerousGetHandle());
        }

        return frames;
    }
}
