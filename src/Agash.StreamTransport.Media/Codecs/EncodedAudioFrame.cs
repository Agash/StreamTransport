namespace Agash.StreamTransport.Media;

/// <summary>An encoded audio packet, borrowed.</summary>
/// <param name="data">The packet.</param>
/// <param name="codec">The codec.</param>
/// <param name="timestamp">When its first sample was captured.</param>
/// <param name="duration">How long it plays.</param>
public readonly ref struct EncodedAudioFrame(
    ReadOnlySpan<byte> data,
    AudioCodecId codec,
    MediaTimestamp timestamp,
    TimeSpan duration
)
{
    /// <summary>Gets the packet.</summary>
    public ReadOnlySpan<byte> Data { get; } = data;

    /// <summary>Gets the codec.</summary>
    public AudioCodecId Codec { get; } = codec;

    /// <summary>Gets when its first sample was captured.</summary>
    public MediaTimestamp Timestamp { get; } = timestamp;

    /// <summary>Gets how long it plays.</summary>
    public TimeSpan Duration { get; } = duration;

    /// <summary>Gets or initializes the level of the audio it encodes (RFC 6464), when measured.</summary>
    public AudioLevel? Level { get; init; }
}
