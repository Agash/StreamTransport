using System.Collections.Immutable;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// How the FFmpeg encoder and decoder factories behave. The services they use (logging, metrics, the
/// clock) come from their constructors, which dependency injection fills.
/// </summary>
public sealed class FFmpegCodecOptions
{
    /// <summary>
    /// Gets or initializes a value indicating whether FFmpeg's own log (<c>av_log</c>) goes to the container's logging, under categories such as
    /// <c>FFmpeg.AVCodecContext</c>, instead of to stderr. FFmpeg's log is process-wide, so the last
    /// container to register the codecs owns it.
    /// </summary>
    public bool RouteFFmpegLog { get; init; } = true;

    /// <summary>
    /// Gets or initializes private FFmpeg options per encoder, by FFmpeg encoder name (<c>hevc_nvenc</c>), applied over the
    /// built-in real-time settings. An option the encoder does not know fails its open.
    /// </summary>
    public ImmutableDictionary<
        string,
        ImmutableDictionary<string, string>
    > EncoderOptions { get; init; } = [];

    /// <summary>
    /// An encoder's private options: the built-in real-time settings, then the profile's, then the application's.
    /// </summary>
    /// <param name="encoder">FFmpeg's name for the encoder.</param>
    /// <param name="tuning">What it is tuned for.</param>
    /// <param name="profile">The profile's options.</param>
    /// <returns>The options.</returns>
    internal ImmutableDictionary<string, string> For(
        string encoder,
        EncodeTuning tuning,
        ImmutableDictionary<string, string> profile
    )
    {
        ImmutableDictionary<string, string> options = EncoderSettings
            .PrivateOptions(encoder, tuning)
            .SetItems(profile);
        return EncoderOptions.TryGetValue(encoder, out ImmutableDictionary<string, string>? own)
            ? options.SetItems(own)
            : options;
    }
}
