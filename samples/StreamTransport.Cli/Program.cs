#pragma warning disable CA1506 // The program puts the command together from every part it can use.
using System.Runtime.InteropServices;
using Agash.StreamTransport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamTransport.Cli;
#if MACOS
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
    CommandMedia.AddMedia(benchServices, maxBitrate: null);
    await using ServiceProvider bench = benchServices.BuildServiceProvider();
    try
    {
        return Bench.Run(benchArgs, bench);
    }
    catch (FormatException error)
    {
        await Console.Error.WriteLineAsync(error.Message);
        return 2;
    }
}

CommandLine command;
try
{
    command = CommandLine.Parse(args);
}
catch (FormatException error)
{
    await Console.Error.WriteLineAsync(error.Message);
    await Console.Error.WriteLineAsync(CommandLine.Usage);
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
        await Console.Error.WriteLineAsync(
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
    void AddCommandMedia(IServiceCollection media) =>
        CommandMedia.AddMedia(media, command.MaxBitrate);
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
    if (command.List)
    {
        await Commands.ListAsync(provider.GetRequiredService<MediaDevices>(), stop.Token);
        return 0;
    }

    if (command.FeedOutput is { } target)
    {
        await Commands.FeedAsync(command, target, provider, log, stop.Token);
        return 0;
    }

    IMediaSessionFactory sessions = provider.GetRequiredService<IMediaSessionFactory>();
    await using Endpoints endpoints = await Endpoints.CreateAsync(
        command,
        provider.GetRequiredService<MediaDevices>(),
        provider.GetRequiredService<MediaCodecRegistry>(),
        loggers,
        stop.Token
    );
    await (
        command.HttpEndpoint is { } endpoint
            ? Commands.HttpAsync(command, endpoint, endpoints, sessions, log, stop.Token)
            : Commands.RoomAsync(command, endpoints, sessions, loggers, log, stop.Token)
    );
    return 0;
}
