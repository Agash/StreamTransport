using System.Runtime.InteropServices;
using Agash.StreamTransport;
using Agash.StreamTransport.Media;

namespace StreamTransport.Cli;

/// <summary>What the command line asks for.</summary>
internal sealed record CommandLine
{
    public const string Usage = """
        streamtransport list
        streamtransport serve --urls <url> [--video <input>] [--audio <input>] [--measure]
                                                WHEP at /whep playing the inputs, WHIP at /whip/{name} into an
                                                output (or measured), a browser test page at /
        streamtransport analyze <file>          the A/V offset of the test signal in a recording, such as
                                                OBS's, at the recording's presentation times
        streamtransport feed <input> <output> [--pixel-format <f>]
                                                video from an input straight to an output, such as
                                                feed test v4l2:/dev/video42 for a webcam showing the test signal
        streamtransport publish|subscribe --relay <ws-url> --room <name> [options]
        streamtransport publish --whip <url> | subscribe --whep <url> [--token <token>] [options]
                                                the same against a WHIP or WHEP endpoint; the token may
                                                come from STREAMTRANSPORT_TOKEN

          --video <spec>     an input when publishing, an output when subscribing:
                             provider[:name]  such as spout, syphon, pipewire, v4l2, test
                                              (test:grain fills the bitrate, as a game or a camera does)
                             name             an input by its name, or camera for the first camera
                             none
          --audio <spec>     default          the default input when publishing, output when subscribing
                             output           what the default output plays (publish; Windows, Linux)
                             test             the test signal's clicks (publish)
                             none
          --size <WxH>       the capture size asked of a camera
          --fps <rate>       the capture rate asked of a camera
          --pixel-format <f> the pixel format asked of the input, such as nv12 or bgra
                             (the test signal's bgra carries alpha, which --measure then checks)
          --max-fps <n|none> the highest frame rate sent (60 by default; none sends the source's)
          --max-bitrate <k>  the most the congestion controller sends, in kbit/s (10000 by default)
          --record <file>    the encoded video sent or received, as the codec's elementary stream
                             (.h264, .h265 or .obu), which ffprobe, ffplay and FFmpeg read
          --measure          subscribe to a test signal and report A/V offset and latency;
                             with --video the output still shows it
          --profile <name>   interactive | screen | irl | avatar
          --codec <name>     h264 | h265 | av1   the one video codec to offer
          --turn <url>       a turn: or turns: URL, used with --turn-user and --turn-password
          --ice-policy <p>   all | relay   relay sends only through TURN
          --address <list>   only these local addresses: NIC names, addresses, ipv4 or ipv6
          --fec <on|off>     protect sent video with FlexFEC (on for irl)
          --second-path <on|off>   send repairs over a second interface (on for irl)
          --failover <ms>    how long a path may be silent before media moves
          --playout-delay <min-max>   the delay in ms asked of the receiver
          --cryptex <on|off> encrypt RTP header extensions (on)
          --extension-encryption <on|off>   offer RFC 6904 encryption of single extensions (off)
          --priority <p>     verylow | low | medium | high   the DSCP marking (medium)
          --path-mtu <on|off>      search the path MTU (on)
          --restart-after <s>      restart ICE once after this many seconds, as after a network change
          --duration <s>     end after this many seconds, as Ctrl+C would
          --counters         print the session's metrics when it ends
          --ffmpeg <dir>     FFmpeg's shared libraries in place of the packaged ones; defaults to
                     native/ffmpeg/<rid> when eng/UseFFmpeg.cs put a build there
          --insecure         allow a plain ws:// relay on another host (a test network only)
          --verbose          log at debug level

        Published video stays on the GPU from a Spout, Syphon or PipeWire source to the encoder,
        and received video from the decoder to the sink.
        """;

    /// <summary>Gets a value indicating whether to list the inputs and outputs and stop.</summary>
    public bool List { get; init; }

    /// <summary>Gets a value indicating whether to publish; false to subscribe.</summary>
    public bool Publish { get; init; }

    /// <summary>Gets a value indicating whether to serve WHIP and WHEP at <see cref="Relay"/>, the URL to listen on.</summary>
    public bool Serve { get; init; }

    /// <summary>Gets the output the input's video goes to, for <c>feed</c>.</summary>
    public string? FeedOutput { get; init; }

    /// <summary>Gets the relay's WebSocket URL.</summary>
    public Uri Relay { get; init; } = new("ws://localhost");

    /// <summary>Gets the room to join.</summary>
    public string Room { get; init; } = string.Empty;

    /// <summary>Gets a value indicating whether a plain ws relay is allowed on another host, for a test network.</summary>
    public bool Insecure { get; init; }

    /// <summary>Gets a WHIP endpoint to publish to or a WHEP endpoint to play, in place of a relay room.</summary>
    public Uri? HttpEndpoint { get; init; }

    /// <summary>Gets the bearer token for <see cref="HttpEndpoint"/>, or null.</summary>
    public string? Token { get; init; }

    /// <summary>Gets the video endpoint spec, or null for none.</summary>
    public string? Video { get; init; }

    /// <summary>Gets the audio endpoint spec, or null for none.</summary>
    public string? Audio { get; init; }

    /// <summary>Gets the capture mode asked of a video input.</summary>
    public VideoInputRequest Capture { get; init; } = new();

    /// <summary>Gets how the session is set up.</summary>
    public MediaSessionOptions Session { get; init; } =
        MediaSessionOptions.For(MediaProfile.InteractiveP2P);

    /// <summary>Gets the most the congestion controller may send, in bits per second; its default when null.</summary>
    public long? MaxBitrate { get; init; }

    /// <summary>Gets a value indicating whether a subscriber measures a received test signal.</summary>
    public bool Measure { get; init; }

    /// <summary>Gets where the encoded video sent or received is recorded, or null for nowhere.</summary>
    public string? Record { get; init; }

    /// <summary>Gets how long the command runs, or null until it is stopped.</summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>Gets when the sessions restart ICE, or null for never.</summary>
    public TimeSpan? RestartAfter { get; init; }

    /// <summary>Gets a value indicating whether the metrics are printed at the end.</summary>
    public bool Counters { get; init; }

    /// <summary>Gets a value indicating whether to log at debug level.</summary>
    public bool Verbose { get; init; }

    /// <summary>Gets where FFmpeg's shared libraries are, or null for the system's.</summary>
    public string? FFmpeg { get; init; } = RepositoryFFmpeg();

    /// <summary>Reads the command line.</summary>
    /// <param name="args">The arguments.</param>
    /// <returns>What it asks for.</returns>
    /// <exception cref="FormatException">It asks for nothing this program knows.</exception>
    public static CommandLine Parse(string[] args)
    {
        if (args is ["list"])
        {
            return new CommandLine { List = true };
        }

        if (args is ["feed", string input, string output, .. string[] feed])
        {
            var options = CommandOptions.Read(feed);
            return options.Complete(Feed(input, output, options));
        }

        if (args is [("serve" or "publish" or "subscribe") and var verb, .. string[] rest])
        {
            var options = CommandOptions.Read(rest);
            return options.Complete(
                verb == "serve" ? Served(options) : Joined(options, publish: verb == "publish")
            );
        }

        throw new FormatException("Say list, feed, serve, publish or subscribe first.");
    }

    /// <summary>Finds an FFmpeg build eng/UseFFmpeg.cs put beside a checkout, in place of the packaged one.</summary>
    /// <returns>Its folder, or null.</returns>
    internal static string? RepositoryFFmpeg()
    {
        for (
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent
        )
        {
            string natives = Path.Combine(
                directory.FullName,
                "native",
                "ffmpeg",
                RuntimeInformation.RuntimeIdentifier
            );
            if (Directory.Exists(natives))
            {
                return natives;
            }
        }

        return null;
    }

    private static CommandLine Feed(string input, string output, CommandOptions options) =>
        new()
        {
            Publish = true,
            Video = input,
            FeedOutput = output,
            Capture = new VideoInputRequest
            {
                Size = options.Size("size") ?? new VideoSize(1280, 720),
                FrameRate = options.Number("fps") ?? 30,
                PixelFormat = options.Named<PixelFormat>("pixel-format"),
            },
        };

    private static CommandLine Served(CommandOptions options) =>
        Common(options) with
        {
            Publish = true,
            Serve = true,
            Relay = options.Address("urls") ?? new Uri("http://[::]:8090"),
        };

    private static CommandLine Joined(CommandOptions options, bool publish)
    {
        CommandLine command = Common(options) with
        {
            Publish = publish,
            Insecure = options.Has("insecure"),
            RestartAfter = options.Number("restart-after") is { } seconds
                ? TimeSpan.FromSeconds(seconds)
                : null,
        };
        return options.Address(publish ? "whip" : "whep") is { } endpoint
            ? command with
            {
                HttpEndpoint = endpoint,
                Token = options.Text("token")
                    ?? Environment.GetEnvironmentVariable("STREAMTRANSPORT_TOKEN"),
            }
            : command with
            {
                Relay = options.Address("relay")
                    ?? throw new FormatException("--relay is required."),
                Room = options.Text("room") ?? throw new FormatException("--room is required."),
            };
    }

    // What publishing, subscribing and serving share.
    private static CommandLine Common(CommandOptions options) =>
        new()
        {
            Video = Endpoint(options.Text("video"), DefaultVideo()),
            Audio = Endpoint(options.Choice("audio"), "default"),
            Capture = new VideoInputRequest
            {
                Size = options.Size("size"),
                FrameRate = options.Number("fps"),
                PixelFormat = options.Named<PixelFormat>("pixel-format"),
            },
            Session = SessionSetup.Read(options),
            MaxBitrate = options.Number("max-bitrate") is { } kbps ? (long)(kbps * 1000) : null,
            Measure = options.Has("measure"),
            Record = options.Text("record"),
            Duration = options.Number("duration") is { } seconds
                ? TimeSpan.FromSeconds(seconds)
                : null,
            Counters = options.Has("counters"),
            Verbose = options.Has("verbose"),
            FFmpeg = options.Text("ffmpeg") ?? RepositoryFFmpeg(),
        };

    private static string? Endpoint(string? spec, string otherwise) =>
        spec is "none" ? null : spec ?? otherwise;

    // What this platform shares video on.
    private static string DefaultVideo()
    {
        if (OperatingSystem.IsWindows())
        {
            return "spout";
        }

        return OperatingSystem.IsMacOS() ? "syphon" : "pipewire";
    }
}
