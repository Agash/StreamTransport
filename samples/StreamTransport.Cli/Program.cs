using System.Globalization;
using System.Runtime.InteropServices;
using Agash.StreamTransport;
using Agash.StreamTransport.Http;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.TestSignal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamTransport.Cli;
#if MACOS
using Agash.StreamTransport.MacOS;
using Syphon.NET;
#endif

// streamtransport: publish this machine's shared video and audio to a relay room, or receive a room's
// stream into the platform's own sharing (Spout, Syphon, PipeWire), for OBS and the like to pick up.
if (args is ["analyze", string recording])
{
    return Analyze.Run(recording, CommandLine.RepositoryFFmpeg());
}

if (args is ["bench", .. string[] benchArgs])
{
    if (CommandLine.RepositoryFFmpeg() is { } ffmpeg)
    {
        FFmpeg.Interop.FFmpegLibraries.SearchDirectory = ffmpeg;
    }

    ServiceCollection benchServices = new();
    benchServices.AddSingleton<ILoggerFactory>(_ =>
        LoggerFactory.Create(builder =>
            builder.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning)
        )
    );
    AddMedia(benchServices, maxBitrate: null);
    await using ServiceProvider bench = benchServices.BuildServiceProvider();
    return Bench.Run(benchArgs, bench);
}

CommandLine command;
try
{
    command = CommandLine.Parse(args);
}
catch (FormatException error)
{
    Console.Error.WriteLine(error.Message);
    Console.Error.WriteLine(CommandLine.Usage);
    return 2;
}

#if MACOS
// Syphon finds servers through the main run loop, which a console host hands over while it works.
return SyphonMainLoop.Run(() => GuardedAsync(command));
#else
return await GuardedAsync(command);
#endif

// A command that fails says why and exits with an error, rather than the runtime aborting the process.
static async Task<int> GuardedAsync(CommandLine command)
{
    try
    {
        return await RunAsync(command);
    }
    catch (Exception error) when (error is not OutOfMemoryException)
    {
        Exception cause = error.GetBaseException();
        Console.Error.WriteLine(
            ReferenceEquals(cause, error)
                ? $"streamtransport: {error.Message}"
                : $"streamtransport: {error.Message} {cause.Message}"
        );
        return 1;
    }
}

static async Task<int> RunAsync(CommandLine command)
{
    using ILoggerFactory loggers = LoggerFactory.Create(builder =>
        builder
            .AddSimpleConsole(options =>
            {
                options.SingleLine = true;
                options.TimestampFormat = "HH:mm:ss.fff ";
            })
            .SetMinimumLevel(command.Verbose ? LogLevel.Debug : LogLevel.Information)
    );
    ILogger log = loggers.CreateLogger("streamtransport");

    if (command.FFmpeg is not null)
    {
        FFmpeg.Interop.FFmpegLibraries.SearchDirectory = command.FFmpeg;
    }

    using Counters? counters = command.Counters ? new Counters() : null;
    ServiceCollection services = new();
    services.AddSingleton(loggers);
    void AddCommandMedia(IServiceCollection media) => AddMedia(media, command.MaxBitrate);
    AddCommandMedia(services);

    // Ctrl+C, and SIGTERM from a service manager or kill, end the command cleanly, so servers it
    // published (a Syphon server, a Spout sender) retire and receivers can find the next one.
    using CancellationTokenSource stop = new(
        command.Duration ?? Timeout.InfiniteTimeSpan,
        TimeProvider.System
    );
    void Stop(PosixSignalContext context)
    {
        context.Cancel = true;
        stop.Cancel();
    }

    using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
    using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);

#if !MACOS
    if (command.Serve)
    {
        return await Serve.RunAsync(command, AddCommandMedia, loggers, stop.Token);
    }
#endif

    await using ServiceProvider provider = services.BuildServiceProvider();
    MediaDevices devices = provider.GetRequiredService<MediaDevices>();
    if (command.List)
    {
        foreach (VideoInputInfo input in await devices.GetVideoInputsAsync(stop.Token))
        {
            string modes = input.Modes.IsEmpty
                ? string.Empty
                : $", {input.Modes.Length} modes, largest {input.Modes.MaxBy(static m => (long)m.Size.Width * m.Size.Height)}";
            Console.WriteLine(
                $"video  {input.Provider}:{input.Id}  {input.Name} ({input.Kind}){modes}"
            );
        }

        foreach (AudioInputInfo input in await devices.GetAudioInputsAsync(stop.Token))
        {
            Console.WriteLine($"audio  {input.Provider}:{input.Id}  {input.Name} ({input.Kind})");
        }

        Console.WriteLine($"video outputs: {string.Join(", ", devices.VideoOutputProviders)}");
        Console.WriteLine($"audio outputs: {string.Join(", ", devices.AudioOutputProviders)}");
        foreach (AudioOutputInfo output in await devices.GetAudioOutputsAsync(stop.Token))
        {
            Console.WriteLine(
                $"play   {output.Provider}:{output.Id}  {output.Name}{(output.IsDefault ? " (default)" : "")}"
            );
        }

        return 0;
    }

    if (command.FeedOutput is { } target)
    {
        int colon = target.IndexOf(':', StringComparison.Ordinal);
        // ! This command is parsed only with a video input.
        using IVideoInput input = await devices.OpenVideoInputAsync(
            command.Video!,
            command.Capture,
            stop.Token
        );
        using IVideoOutput output = await devices.CreateVideoOutputAsync(
            colon < 0 ? target : target[..colon],
            colon < 0 ? "StreamTransport" : target[(colon + 1)..],
            stop.Token
        );
        using (provider.GetRequiredService<MediaCodecRegistry>().Route(input, output))
        {
            log.LogInformation(
                "Feeding {Input} to {Output}; Ctrl+C stops.",
                input.Info.Name,
                output.Name
            );
            TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using (stop.Token.Register(() => stopped.TrySetResult()))
            {
                await stopped.Task;
            }
        }

        return 0;
    }

    IMediaSessionFactory sessions = provider.GetRequiredService<IMediaSessionFactory>();
    await using Endpoints endpoints = await Endpoints.CreateAsync(
        command,
        devices,
        provider.GetRequiredService<MediaCodecRegistry>(),
        loggers,
        stop.Token
    );
    if (command.HttpEndpoint is { } endpoint)
    {
        HttpSignalingOptions signaling = new()
        {
            BearerToken = command.Token,
            AllowInsecureHttp = command.Insecure,
        };
        await using HttpMediaSession media = command.Publish
            ? await WhipClient.PublishAsync(
                sessions,
                endpoint,
                endpoints.Media,
                command.Session,
                signaling,
                log,
                stop.Token
            )
            : await WhepClient.PlayAsync(
                sessions,
                endpoint,
                endpoints.Media,
                command.Session,
                signaling,
                log,
                stop.Token
            );
        await ReportAsync(() => [media.Session], log, stop.Token, endpoints.Analyzer);
        return 0;
    }

    PeerRole role = command.Publish ? PeerRole.Publisher : PeerRole.Subscriber;
    await using RoomClient room = await RoomClient.ConnectAsync(
        command.Relay,
        new RoomCode(command.Room),
        role,
        command.Insecure,
        stop.Token
    );

    log.LogInformation(
        "{Role} in room {Room} through {Relay}; Ctrl+C stops.",
        role,
        command.Room,
        command.Relay
    );
    if (command.Publish)
    {
        await using MediaPublisher publisher = new(
            room,
            sessions,
            endpoints.Media,
            command.Session,
            loggers.CreateLogger<MediaPublisher>()
        );
        publisher.Start();
        await ReportAsync(() => publisher.Sessions.Select(s => s.Session), log, stop.Token);
    }
    else
    {
        await using MediaSubscriber subscriber = new(
            room,
            sessions,
            endpoints.Media,
            command.Session,
            loggers.CreateLogger<MediaSubscriber>()
        );
        subscriber.Start();
        await ReportAsync(
            () => subscriber.Session is { } s ? [s] : [],
            log,
            stop.Token,
            endpoints.Analyzer
        );
    }

    return 0;
}

// The media every command uses: sessions, codecs and the platform's inputs and outputs.
static void AddMedia(IServiceCollection services, long? maxBitrate)
{
    services
        .AddStreamTransport()
        .AddStreamTransportWebRtc(configureCongestionControl: scream =>
        {
            if (maxBitrate is { } most)
            {
                scream.MaxBitrateBps = most;
            }
        })
        .AddFFmpegCodecs()
        .AddOpusCodecs();
    if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
    {
        services.AddWindowsMedia();
    }
    else if (OperatingSystem.IsLinux())
    {
        services.AddLinuxMedia();
    }
#if MACOS
    services.AddMacOSMedia();
#endif
}

// Every few seconds until Ctrl+C: each session's path and what it has sent and received.
static async Task ReportAsync(
    Func<IEnumerable<IMediaSession>> sessions,
    ILogger log,
    CancellationToken stop,
    TestSignalAnalyzer? analyzer = null
)
{
    using PeriodicTimer every = new(TimeSpan.FromSeconds(5), TimeProvider.System);
    try
    {
        while (await every.WaitForNextTickAsync(stop))
        {
            Report();
        }
    }
    catch (OperationCanceledException)
    {
        // Deliberately not logged: Ctrl+C is how the command ends.
        Report();
    }

    void Report()
    {
        foreach (IMediaSession session in sessions())
        {
            MediaSessionStatistics statistics = session.Statistics;
            log.LogInformation(
                "{State} over {Route}: sent {VideoSent} video, {AudioSent} audio; decoded {VideoDecoded} video, {AudioDecoded} audio; {Bitrate} kbit/s target; lip sync {LipSync}; audio output offset {AudioOffset} ms.",
                session.State,
                session.Route is { } route ? $"{route.Local} -> {route.Remote}" : "no path yet",
                statistics.VideoFramesSent,
                statistics.AudioFramesSent,
                statistics.VideoFramesDecoded,
                statistics.AudioFramesDecoded,
                session.Transport.Capacity.TargetBitsPerSecond / 1000,
                statistics.AvSyncOffset is { } offset
                    ? string.Create(
                        CultureInfo.InvariantCulture,
                        $"{offset.TotalMilliseconds:0.0} ms"
                    )
                    : "not measured",
                statistics.AudioOutputOffset.TotalMilliseconds
            );
        }

        if (analyzer is not null)
        {
            log.LogInformation("Test signal: {Measurement}.", analyzer.Measure());
        }
    }
}
