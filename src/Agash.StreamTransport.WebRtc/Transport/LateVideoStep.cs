namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>What <see cref="LateVideo"/> does with an encoded frame.</summary>
internal enum LateVideoStep
{
    /// <summary>Queue it.</summary>
    Send,

    /// <summary>Drop it: a keyframe is on its way that does not need it.</summary>
    Skip,

    /// <summary>Drop it and ask the encoder for a keyframe.</summary>
    SkipAndRequestKeyframe,

    /// <summary>Drop what waits and queue this keyframe in its place.</summary>
    Replace,
}
