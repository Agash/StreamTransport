using Agash.StreamTransport.Windows.Tests.Native;
using Agash.StreamTransport.Windows.Wasapi;

namespace Agash.StreamTransport.Windows.Tests;

/// <summary>
/// The default output's volume, read for a test and its mute undone for the test's duration.
/// </summary>
/// <remarks>
/// Loopback capture hears the mix after the endpoint's software volume, so what a test reads back
/// depends on where the machine's volume sits. Disposing restores the mute state as it was.
/// </remarks>
internal sealed class DefaultOutputVolume : IDisposable
{
    private readonly ComPtr<IAudioEndpointVolume> _volume;
    private readonly bool _wasMuted;

    private DefaultOutputVolume(ComPtr<IAudioEndpointVolume> volume)
    {
        _volume = volume;
        int muted;
        float level;

        // SAFETY: the calls fill in what they are given.
        unsafe
        {
            volume.Object.GetMute(&muted);
            volume.Object.GetMasterVolumeLevel(&level);
        }

        _wasMuted = muted != 0;
        LevelDecibels = level;
    }

    /// <summary>Gets the output's level, in dB: 0 at full volume.</summary>
    public float LevelDecibels { get; }

    /// <summary>Gets what the volume does to an amplitude: 1 at full volume.</summary>
    public double Gain => Math.Pow(10, LevelDecibels / 20);

    /// <summary>Opens the default render endpoint's volume and unmutes it until disposed.</summary>
    public static DefaultOutputVolume Unmuted()
    {
        DefaultOutputVolume opened = new(
            WasapiDevices.Activate<IAudioEndpointVolume>(WasapiEndpoint.DefaultOutput)
        );
        if (opened._wasMuted)
        {
            opened.Mute(muted: false);
        }

        return opened;
    }

    public void Dispose()
    {
        if (_wasMuted)
        {
            Mute(muted: true);
        }

        _volume.Dispose();
    }

    private void Mute(bool muted)
    {
        // SAFETY: no event context is passed.
        unsafe
        {
            _volume.Object.SetMute(muted ? 1 : 0, pguidEventContext: null);
        }
    }
}
