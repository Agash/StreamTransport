using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>Counters of a session's media, for telemetry.</summary>
/// <param name="VideoFramesSent">Encoded video frames handed to the link.</param>
/// <param name="AudioFramesSent">Encoded audio frames handed to the link.</param>
/// <param name="AudioFramesDecoded">Received audio frames decoded.</param>
/// <param name="VideoFramesDropped">Source frames dropped because the encoder was busy.</param>
/// <param name="VideoFramesDecoded">Received video frames decoded.</param>
/// <param name="VideoFramesFailed">Received video frames the decoder rejected.</param>
/// <param name="VideoFramesSkipped">Received video frames dropped undecoded because the decoder or output fell behind.</param>
/// <param name="VideoFramesLate">
/// Decoded pictures that went unshown because synced playout fell behind and a later one was already due.
/// </param>
/// <param name="AudioConcealed">Audio gaps filled by concealment.</param>
/// <param name="AudioRecovered">Lost audio packets rebuilt from redundancy.</param>
/// <param name="PlayoutDelay">The synced playout buffer depth; zero when frames play on arrival.</param>
/// <param name="AvSyncOffset">
/// The lip sync measured where frames reach the sinks, smoothed: the capture instant of the video shown less
/// that of the audio heard with it, positive when audio lags video; null until both have played.
/// </param>
/// <param name="AudioOutputOffset">
/// How much later than its slot audio plays: <see cref="IMediaSession.AudioOutputOffset"/> when set, else
/// the video output's reported latency less the audio output's, so both reach the viewer together.
/// </param>
public readonly record struct MediaSessionStatistics(
    int VideoFramesSent,
    int AudioFramesSent,
    int AudioFramesDecoded,
    int VideoFramesDropped,
    int VideoFramesDecoded,
    int VideoFramesFailed,
    int VideoFramesSkipped,
    int VideoFramesLate,
    int AudioConcealed,
    int AudioRecovered,
    TimeSpan PlayoutDelay,
    TimeSpan? AvSyncOffset,
    TimeSpan AudioOutputOffset
);
