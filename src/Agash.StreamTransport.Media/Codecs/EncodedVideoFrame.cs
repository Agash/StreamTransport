namespace Agash.StreamTransport.Media;

/// <summary>
/// An encoded video access unit, borrowed from the encoder: valid only for the call it is passed to.
/// </summary>
/// <param name="data">
/// The access unit in the codec's byte-stream format: Annex B for H.264 and H.265, low-overhead OBUs
/// with temporal delimiters for AV1.
/// </param>
/// <param name="codec">The codec.</param>
/// <param name="keyframe">Whether it can be decoded on its own.</param>
/// <param name="timestamp">The timestamp of the frame it encodes.</param>
public readonly ref struct EncodedVideoFrame(
    ReadOnlySpan<byte> data,
    VideoCodecId codec,
    bool keyframe,
    MediaTimestamp timestamp
)
{
    /// <summary>Gets the access unit.</summary>
    public ReadOnlySpan<byte> Data { get; } = data;

    /// <summary>Gets the codec.</summary>
    public VideoCodecId Codec { get; } = codec;

    /// <summary>Gets a value indicating whether it can be decoded on its own.</summary>
    public bool Keyframe { get; } = keyframe;

    /// <summary>Gets the timestamp of the frame it encodes.</summary>
    public MediaTimestamp Timestamp { get; } = timestamp;

    /// <summary>
    /// Gets or initializes how to turn the decoded picture upright: the orientation of the frame it encodes, which the transport
    /// signals beside the picture (RFC 7742 section 4) rather than rotating it.
    /// </summary>
    public VideoOrientation Orientation { get; init; }

    /// <summary>Keeps the access unit past the call, in pooled memory.</summary>
    /// <returns>A lease, released exactly once by disposing it.</returns>
    public EncodedVideoFrameLease Retain() => new(in this);
}
