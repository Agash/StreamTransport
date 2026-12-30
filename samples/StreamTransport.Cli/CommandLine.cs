using System.Globalization;
using System.Runtime.InteropServices;
using Agash.StreamTransport;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Transport;

namespace StreamTransport.Cli;

/// <summary>What the command line asks for.</summary>
/// <param name="List">List the inputs and outputs and stop.</param>
/// <param name="Publish">Publish when true, subscribe when false.</param>
/// <param name="Relay">The relay's WebSocket URL.</param>
/// <param name="Room">The room to join.</param>
/// <param name="Video">The video endpoint spec, or null for none.</param>
/// <param name="Audio">The audio endpoint spec, or null for none.</param>
/// <param name="Session">How the session is set up.</param>
/// <param name="Verbose">Whether to log at debug level.</param>
/// <param name="FFmpeg">Where FFmpeg's shared libraries are, or null for the system's.</param>
/// <param name="Capture">The capture mode asked of a video input.</param>
/// <param name="Measure">Whether a subscriber measures a received test signal.</param>
/// <param name="FeedOutput">For <c>feed</c>, the output the input's video goes to.</param>
/// <param name="Serve">Serve WHIP and WHEP at <paramref name="Relay"/>, which is the URL to listen on.</param>
internal sealed record CommandLine(
    bool List,
    bool Publish,
    Uri Relay,
    string Room,
    string? Video,
    string? Audio,
    MediaSessionOptions Session,
    bool Verbose,
    string? FFmpeg,
    VideoInputRequest Capture,
    bool Measure,
    string? FeedOutput = null,
    bool Serve = false
)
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
          --duration <s>     end after this many seconds, as Ctrl+C would
          --counters         print the session's metrics when it ends
          --ffmpeg <dir>     FFmpeg's shared libraries in place of the packaged ones; defaults to
                     native/ffmpeg/<rid> when eng/fetch-ffmpeg.ps1 put a build there
          --insecure         allow a plain ws:// relay on another host (a test network only)
          --verbose          log at debug level

        Published video stays on the GPU from a Spout, Syphon or PipeWire source to the encoder,
        and received video from the decoder to the sink.
        """;

    /// <summary>Gets or initializes a value indicating whether a plain ws relay is allowed on another host, for a test network.</summary>
    public bool Insecure { get; init; }

    /// <summary>Gets or initializes a WHIP endpoint to publish to or a WHEP endpoint to play, in place of a relay room.</summary>
    public Uri? HttpEndpoint { get; init; }

    /// <summary>Gets or initializes the bearer token for <see cref="HttpEndpoint"/>, or null.</summary>
    public string? Token { get; init; }

    /// <summary>Gets or initializes the most the congestion controller may send, in bits per second; its default when null.</summary>
    public long? MaxBitrate { get; init; }

    /// <summary>Gets or initializes how long the command runs, or null until it is stopped.</summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>Gets or initializes a value indicating whether the metrics are printed at the end.</summary>
    public bool Counters { get; init; }

    /// <summary>Gets or initializes where the encoded video sent or received is recorded, or null for nowhere.</summary>
    public string? Record { get; init; }

    public static CommandLine Parse(string[] args)
    {
        if (args is ["list"])
        {
            return new CommandLine(
                List: true,
                Publish: false,
                new Uri("ws://localhost"),
                string.Empty,
                Video: null,
                Audio: null,
                MediaSessionOptions.For(MediaProfile.InteractiveP2P),
                Verbose: false,
                RepositoryFFmpeg(),
                new VideoInputRequest(),
                Measure: false
            );
        }

        if (args is ["feed", string input, string output, .. string[] feedOptions])
        {
            Dictionary<string, string?> feedNamed = Named(feedOptions);
            return new CommandLine(
                List: false,
                Publish: true,
                new Uri("ws://localhost"),
                string.Empty,
                input,
                Audio: null,
                MediaSessionOptions.For(MediaProfile.InteractiveP2P),
                Verbose: false,
                RepositoryFFmpeg(),
                new VideoInputRequest
                {
                    Size = SizeOption(feedNamed) ?? new VideoSize(1280, 720),
                    FrameRate = Value(feedNamed, "fps") is { } feedFps
                        ? double.Parse(feedFps, CultureInfo.InvariantCulture)
                        : 30,
                    PixelFormat = PixelFormatOption(feedNamed),
                },
                Measure: false,
                output
            );
        }

        if (args is ["serve", ..])
        {
            int urls = Array.IndexOf(args, "--urls");
            string listen =
                urls >= 0 && urls + 1 < args.Length ? args[urls + 1] : "http://[::]:8090";
            string[] rest =
            [
                .. args[1..].Where((_, i) => urls < 0 || (i != urls - 1 && i != urls)),
            ];
            return Parse(["publish", "--relay", listen, "--room", "serve", .. rest]) with
            {
                Serve = true,
            };
        }

        if (args.Length == 0 || args[0] is not ("publish" or "subscribe"))
        {
            throw new FormatException("Say list, serve, publish or subscribe first.");
        }

        Dictionary<string, string?> named = Named(args.AsSpan(1));

        MediaProfile profile = Choice(named, "profile") switch
        {
            null or "interactive" => MediaProfile.InteractiveP2P,
            "screen" => MediaProfile.ScreenShare,
            "irl" => MediaProfile.IrlContribution,
            "avatar" => MediaProfile.AvatarTransparent,
            string other => throw new FormatException($"No profile '{other}'."),
        };
        var session = MediaSessionOptions.For(profile);
        WebRtcTransportOptions transport = new(session.Transport)
        {
            ForwardErrorCorrection = Switch(named, "fec")
                ?? session.Transport.ForwardErrorCorrection,
            RepairOverSecondPath = Switch(named, "second-path")
                ?? session.Transport.RepairOverSecondPath,
            PathFailover = Value(named, "failover") is { } failover
                ? TimeSpan.FromMilliseconds(double.Parse(failover, CultureInfo.InvariantCulture))
                : session.Transport.PathFailover,
            RequestedPlayoutDelay = Value(named, "playout-delay") is { } delay
                ? PlayoutDelay(delay)
                : session.Transport.RequestedPlayoutDelay,
            LocalAddressPreferences = Value(named, "address") is { } addresses
                ? [.. addresses.Split(',')]
                : [],
            Cryptex = Switch(named, "cryptex") ?? true,
            EncryptHeaderExtensions = Switch(named, "extension-encryption") ?? false,
            NetworkPriority = Value(named, "priority") is { } priority
                ? Enum.Parse<NetworkPriority>(priority, ignoreCase: true)
                : NetworkPriority.Medium,
            PathMtu = Switch(named, "path-mtu") ?? true ? new PathMtuOptions() : null,
        };
        if (Choice(named, "codec") is { } codec)
        {
            session = session with
            {
                VideoCodecs =
                [
                    codec switch
                    {
                        "h264" => VideoCodecId.H264,
                        "h265" => VideoCodecId.H265,
                        "av1" => VideoCodecId.AV1,
                        _ => throw new FormatException($"No codec '{codec}'."),
                    },
                ],
            };
        }

        if (Value(named, "turn") is { } turn)
        {
            transport = transport with
            {
                IceServers =
                [
                    new IceServer(
                        [turn],
                        Value(named, "turn-user")
                            ?? throw new FormatException("--turn needs --turn-user."),
                        Value(named, "turn-password")
                            ?? throw new FormatException("--turn needs --turn-password.")
                    ),
                ],
            };
        }

        transport = transport with
        {
            IceTransportPolicy = Choice(named, "ice-policy") switch
            {
                null or "all" => IceTransportPolicy.All,
                "relay" => IceTransportPolicy.Relay,
                string other => throw new FormatException($"No ICE policy '{other}'."),
            },
        };

        session = session with
        {
            Transport = transport,
            // "none" lifts the cap, so the source's own rate is what is sent.
            MaxFrameRate = Choice(named, "max-fps") switch
            {
                null => session.MaxFrameRate,
                "none" => null,
                string rate => double.Parse(rate, CultureInfo.InvariantCulture),
            },
        };

        VideoInputRequest capture = new()
        {
            Size = SizeOption(named),
            FrameRate = Value(named, "fps") is { } fps
                ? double.Parse(fps, CultureInfo.InvariantCulture)
                : null,
            PixelFormat = PixelFormatOption(named),
        };
        string http = args[0] == "publish" ? "whip" : "whep";
        return new CommandLine(
            List: false,
            args[0] == "publish",
            new Uri(
                Value(named, http)
                    ?? Value(named, "relay")
                    ?? throw new FormatException("--relay is required.")
            ),
            Value(named, http) is not null
                ? string.Empty
                : Value(named, "room") ?? throw new FormatException("--room is required."),
            Value(named, "video") is "none" ? null : Value(named, "video") ?? Default(),
            Choice(named, "audio") is "none" ? null : Choice(named, "audio") ?? "default",
            session,
            named.ContainsKey("verbose"),
            Value(named, "ffmpeg") ?? RepositoryFFmpeg(),
            capture,
            named.ContainsKey("measure")
        )
        {
            Insecure = named.ContainsKey("insecure"),
            HttpEndpoint = Value(named, http) is { } endpoint ? new Uri(endpoint) : null,
            Token = Value(named, "token")
                ?? Environment.GetEnvironmentVariable("STREAMTRANSPORT_TOKEN"),
            MaxBitrate = Value(named, "max-bitrate") is { } kbps
                ? long.Parse(kbps, CultureInfo.InvariantCulture) * 1000
                : null,
            Record = Value(named, "record"),
            Counters = named.ContainsKey("counters"),
            Duration = Value(named, "duration") is { } duration
                ? TimeSpan.FromSeconds(double.Parse(duration, CultureInfo.InvariantCulture))
                : null,
        };
    }

    // An FFmpeg build eng/fetch-ffmpeg.ps1 put beside a checkout, in place of the packaged one.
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

    // What this platform shares video on: the input or output by default.
    private static string Default()
    {
        if (OperatingSystem.IsWindows())
        {
            return "spout";
        }

        return OperatingSystem.IsMacOS() ? "syphon" : "pipewire";
    }

    // Options as --name value pairs, with the few flags that take none.
    private static Dictionary<string, string?> Named(ReadOnlySpan<string> options)
    {
        Dictionary<string, string?> named = [with(StringComparer.Ordinal)];
        for (int i = 0; i < options.Length; i++)
        {
            string key = options[i];
            if (!key.StartsWith("--", StringComparison.Ordinal))
            {
                throw new FormatException($"Unexpected '{key}'.");
            }

            bool flag = key is "--verbose" or "--measure" or "--insecure" or "--counters";
            if (flag)
            {
                named[key[2..]] = null;
            }
            else if (i + 1 < options.Length)
            {
                named[key[2..]] = options[++i];
            }
            else
            {
                throw new FormatException($"{key} needs a value.");
            }
        }

        return named;
    }

    private static VideoSize? SizeOption(Dictionary<string, string?> named) =>
        Value(named, "size") is { } size
            ? new VideoSize(
                int.Parse(size.Split('x')[0], CultureInfo.InvariantCulture),
                int.Parse(size.Split('x')[1], CultureInfo.InvariantCulture)
            )
            : null;

    private static PixelFormat? PixelFormatOption(Dictionary<string, string?> named)
    {
        if (Value(named, "pixel-format") is { } format)
        {
            if (
                Enum.TryParse(format, ignoreCase: true, out PixelFormat parsed)
                && Enum.IsDefined(parsed)
            )
            {
                return parsed;
            }

            throw new FormatException($"No pixel format '{format}'.");
        }

        return null;
    }

    private static string? Value(Dictionary<string, string?> named, string key) =>
        named.TryGetValue(key, out string? value) ? value : null;

    private static bool? Switch(Dictionary<string, string?> named, string key) =>
        Choice(named, key) switch
        {
            null => null,
            "on" => true,
            "off" => false,
            string other => throw new FormatException($"--{key} is on or off, not '{other}'."),
        };

    private static PlayoutDelayRange PlayoutDelay(string range)
    {
        string[] ends = range.Split('-');
        return ends.Length == 2
            ? new PlayoutDelayRange(
                TimeSpan.FromMilliseconds(double.Parse(ends[0], CultureInfo.InvariantCulture)),
                TimeSpan.FromMilliseconds(double.Parse(ends[1], CultureInfo.InvariantCulture))
            )
            : throw new FormatException("--playout-delay takes two times, such as 0-100.");
    }

    // A value that names one of a fixed set, in any case.
    private static string? Choice(Dictionary<string, string?> named, string key) =>
        Value(named, key)?.ToLower(CultureInfo.InvariantCulture);
}
