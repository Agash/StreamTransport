namespace Agash.StreamTransport.Media;

/// <summary>The format of interleaved PCM audio.</summary>
/// <param name="SampleFormat">The sample type.</param>
/// <param name="SampleRate">Samples per second per channel.</param>
/// <param name="Channels">Channels, interleaved.</param>
public readonly record struct AudioFormat(SampleFormat SampleFormat, int SampleRate, int Channels)
{
    /// <summary>Gets bytes in one sample of one channel.</summary>
    public int BytesPerSample => SampleFormat == SampleFormat.S16 ? 2 : 4;

    /// <summary>Gets bytes in one sample of every channel.</summary>
    public int BytesPerFrame => BytesPerSample * Channels;
}
