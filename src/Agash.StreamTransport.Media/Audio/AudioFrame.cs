using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>
/// Interleaved PCM audio, borrowed: valid only for the call it is passed to. <see cref="Retain"/>
/// copies it into pooled memory for a consumer that keeps it.
/// </summary>
/// <param name="samples">The interleaved samples.</param>
/// <param name="format">Their format.</param>
/// <param name="timestamp">When the first sample was captured.</param>
public readonly ref struct AudioFrame(
    ReadOnlySpan<byte> samples,
    AudioFormat format,
    MediaTimestamp timestamp
)
{
    /// <summary>Initializes a new instance of the <see cref="AudioFrame"/> struct: a frame of floats.</summary>
    /// <param name="samples">The interleaved samples.</param>
    /// <param name="sampleRate">Samples per second per channel.</param>
    /// <param name="channels">Channels, interleaved.</param>
    /// <param name="timestamp">When the first sample was captured.</param>
    public AudioFrame(
        ReadOnlySpan<float> samples,
        int sampleRate,
        int channels,
        MediaTimestamp timestamp
    )
        // SAFETY: a sample's bytes are all its own, with no padding between them.
        : this(
            unsafe(MemoryMarshal.AsBytes(samples)),
            new AudioFormat(SampleFormat.F32, sampleRate, channels),
            timestamp
        ) { }

    /// <summary>Initializes a new instance of the <see cref="AudioFrame"/> struct: a frame of 16-bit integers.</summary>
    /// <param name="samples">The interleaved samples.</param>
    /// <param name="sampleRate">Samples per second per channel.</param>
    /// <param name="channels">Channels, interleaved.</param>
    /// <param name="timestamp">When the first sample was captured.</param>
    public AudioFrame(
        ReadOnlySpan<short> samples,
        int sampleRate,
        int channels,
        MediaTimestamp timestamp
    )
        // SAFETY: a sample's bytes are all its own, with no padding between them.
        : this(
            unsafe(MemoryMarshal.AsBytes(samples)),
            new AudioFormat(SampleFormat.S16, sampleRate, channels),
            timestamp
        ) { }

    /// <summary>Gets the interleaved samples.</summary>
    public ReadOnlySpan<byte> Samples { get; } = samples;

    /// <summary>Gets the samples of an <see cref="SampleFormat.F32"/> frame.</summary>
    /// <exception cref="InvalidOperationException">The frame holds another sample type.</exception>
    // SAFETY: any four bytes are a float, and the processors this runs on read them from any address.
    public ReadOnlySpan<float> Floats =>
        Format.SampleFormat == SampleFormat.F32
            ? unsafe(MemoryMarshal.Cast<byte, float>(Samples))
            : throw new InvalidOperationException($"The samples are {Format.SampleFormat}.");

    /// <summary>Gets the samples of an <see cref="SampleFormat.S16"/> frame.</summary>
    /// <exception cref="InvalidOperationException">The frame holds another sample type.</exception>
    // SAFETY: any two bytes are a short, and the processors this runs on read them from any address.
    public ReadOnlySpan<short> Shorts =>
        Format.SampleFormat == SampleFormat.S16
            ? unsafe(MemoryMarshal.Cast<byte, short>(Samples))
            : throw new InvalidOperationException($"The samples are {Format.SampleFormat}.");

    /// <summary>Gets their format.</summary>
    public AudioFormat Format { get; } = format;

    /// <summary>Gets when the first sample was captured.</summary>
    public MediaTimestamp Timestamp { get; } = timestamp;

    /// <summary>Gets samples per channel.</summary>
    public int SampleCount => Samples.Length / Format.BytesPerFrame;

    /// <summary>Gets how long the frame plays.</summary>
    public TimeSpan Duration => new ClockRate(Format.SampleRate).ToTimeSpan(SampleCount);

    /// <summary>Keeps the frame past the call, in pooled memory.</summary>
    /// <returns>A lease, released exactly once by disposing it.</returns>
    public AudioFrameLease Retain() => AudioFrameLease.Of(in this);
}
