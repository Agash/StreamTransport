using System.Collections.Immutable;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>How a media session is set up.</summary>
public sealed record MediaSessionOptions
{
    /// <summary>Gets or initializes the preset these options came from.</summary>
    public MediaProfile Profile { get; init; } = MediaProfile.InteractiveP2P;

    /// <summary>Gets or initializes the video codecs to offer, most preferred first; each must have an encoder or decoder registered.</summary>
    public ImmutableArray<VideoCodecId> VideoCodecs { get; init; } =
    [VideoCodecId.H264, VideoCodecId.AV1, VideoCodecId.H265];

    /// <summary>Gets or initializes the audio codecs to offer, most preferred first.</summary>
    public ImmutableArray<AudioCodecId> AudioCodecs { get; init; } = [AudioCodecId.Opus];

    /// <summary>
    /// Gets or initializes the transport's settings: the connectivity servers, and a transport's own record for what only it
    /// knows (the WebRTC transport's <c>WebRtcTransportOptions</c>).
    /// </summary>
    public MediaTransportOptions Transport { get; init; } = new();

    /// <summary>Gets or initializes what the video encoder's rate control is tuned for.</summary>
    public EncodeTuning VideoTuning { get; init; } = EncodeTuning.Interactive;

    /// <summary>
    /// Gets or initializes the most video frames sent per second; a faster source, such as a capture of a 144 Hz screen, is
    /// thinned to it. Below it the source's own rate is sent, which rate control measures and plans for.
    /// Null sends every frame the source makes.
    /// </summary>
    public double? MaxFrameRate { get; init; } = 60;

    /// <summary>
    /// Gets or initializes the longest gap between keyframes; zero for keyframes only when a receiver asks. Receivers ask
    /// after loss, so a long interval costs nothing in recovery.
    /// </summary>
    public TimeSpan KeyframeInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Gets or initializes how a sender's transparency travels: <see cref="AlphaLayout.Layer"/> prefers the codec's own alpha
    /// layer where both peers code it (H.265 from VideoToolbox, decoded by FFmpeg) and otherwise packs the
    /// way the picture fits the encoder; <see cref="AlphaLayout.PackSideBySide"/> and
    /// <see cref="AlphaLayout.PackStacked"/> pack that way, and the other only where the picture does not
    /// fit it. The receiver says what it takes.
    /// </summary>
    public AlphaLayout Alpha { get; init; } = AlphaLayout.None;

    /// <summary>Gets or initializes the audio encoder's target bit rate; lower when the peer takes less (its <c>b=TIAS</c>).</summary>
    public int AudioBitsPerSecond { get; init; } = 64_000;

    /// <summary>
    /// Gets or initializes the most video the peer may send this side, in bits per second, signalled in the session description
    /// (<c>b=TIAS</c>); null leaves the rate to congestion control alone.
    /// </summary>
    public long? MaximumReceiveVideoBitsPerSecond { get; init; }

    /// <summary>Gets or initializes what the audio is.</summary>
    public AudioContent AudioContent { get; init; } = AudioContent.Music;

    /// <summary>Gets or initializes the packet loss audio plans redundancy for, in percent.</summary>
    public int AudioExpectedLossPercent { get; init; } = 10;

    /// <summary>
    /// Gets or initializes how the receiver releases frames: synced by capture time by default, so audio and video lip-sync
    /// whatever their paths' latencies, as libwebrtc always syncs them; <see cref="PlayoutMode.OnArrival"/>
    /// for a monitor where the lowest latency matters more than sync.
    /// </summary>
    public PlayoutMode Playout { get; init; } = PlayoutMode.Synced;

    /// <summary>Gets or initializes the shortest playout buffer in synced playout.</summary>
    public TimeSpan MinPlayoutDelay { get; init; } = TimeSpan.FromMilliseconds(40);

    /// <summary>Gets or initializes the longest playout buffer in synced playout.</summary>
    public TimeSpan MaxPlayoutDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Gets or initializes headroom above the measured jitter in synced playout.</summary>
    public TimeSpan PlayoutMargin { get; init; } = TimeSpan.FromMilliseconds(20);

    /// <summary>The options a profile starts from; adjust them with a <c>with</c> expression.</summary>
    /// <param name="profile">The profile.</param>
    /// <returns>The options.</returns>
    public static MediaSessionOptions For(MediaProfile profile) =>
        profile switch
        {
            MediaProfile.InteractiveP2P => new MediaSessionOptions(),
            MediaProfile.ScreenShare => new MediaSessionOptions
            {
                Profile = profile,
                VideoCodecs = [VideoCodecId.AV1, VideoCodecId.H265, VideoCodecId.H264],
                VideoTuning = EncodeTuning.ScreenContent,
            },
            MediaProfile.IrlContribution => new MediaSessionOptions
            {
                Profile = profile,
                VideoCodecs = [VideoCodecId.H265, VideoCodecId.AV1, VideoCodecId.H264],
                VideoTuning = EncodeTuning.LossResilient,
                AudioExpectedLossPercent = 20,
                // Forward error correction repairs loss without a retransmission round trip, which a
                // high-RTT cellular uplink cannot afford; interactive profiles repair with RTX in time.
                Transport = new MediaTransportOptions
                {
                    ForwardErrorCorrection = true,
                    RepairOverSecondPath = true,
                    PathFailover = TimeSpan.FromSeconds(1),
                },
                Playout = PlayoutMode.Synced,
                MaxPlayoutDelay = TimeSpan.FromMilliseconds(800),
                PlayoutMargin = TimeSpan.FromMilliseconds(40),
            },
            MediaProfile.AvatarTransparent => new MediaSessionOptions
            {
                Profile = profile,
                Alpha = AlphaLayout.Layer,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, message: null),
        };
}
