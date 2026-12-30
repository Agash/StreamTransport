namespace Agash.StreamTransport.Media;

/// <summary>What a <see cref="MediaTimestamp"/> measures.</summary>
public enum TimestampKind
{
    /// <summary>When the producer captured the media, as it reported.</summary>
    Capture,

    /// <summary>When StreamTransport first saw the media, because the producer reported no capture time.</summary>
    Observation,
}
