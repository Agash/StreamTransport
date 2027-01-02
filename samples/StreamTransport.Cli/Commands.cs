using System.Globalization;
using Agash.StreamTransport;
using Agash.StreamTransport.Http;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.TestSignal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace StreamTransport.Cli;

/// <summary>What the commands do, each until its token is cancelled.</summary>
internal static partial class Commands
{
    /// <summary>Prints the inputs and outputs of this machine.</summary>
    /// <param name="devices">The machine's devices.</param>
    /// <param name="stop">Ends the command.</param>
    /// <returns>A task that completes once everything is printed.</returns>
    public static async Task ListAsync(MediaDevices devices, CancellationToken stop)
    {
        foreach (VideoInputInfo input in await devices.GetVideoInputsAsync(stop))
        {
            string modes = input.Modes.IsEmpty
                ? string.Empty
                : $", {input.Modes.Length} modes, largest {input.Modes.MaxBy(static m => (long)m.Size.Width * m.Size.Height)}";
            Console.WriteLine(
                $"video  {input.Provider}:{input.Id}  {input.Name} ({input.Kind}){modes}"
            );
        }

        foreach (AudioInputInfo input in await devices.GetAudioInputsAsync(stop))
        {
            Console.WriteLine($"audio  {input.Provider}:{input.Id}  {input.Name} ({input.Kind})");
        }

        foreach (string provider in devices.VideoOutputProviders)
        {
            VideoOutputState state = await devices.GetVideoOutputStateAsync(provider, stop);
            Console.WriteLine($"show   {provider}  {Describe(state)}");
        }

        foreach (VideoOutputInfo output in await devices.GetVideoOutputsAsync(stop))
        {
            Console.WriteLine(
                $"show   {output.Provider}:{output.Id}  {output.Name}  {Describe(output.State)}"
            );
        }

        Console.WriteLine($"audio outputs: {string.Join(", ", devices.AudioOutputProviders)}");
        foreach (AudioOutputInfo output in await devices.GetAudioOutputsAsync(stop))
        {
            Console.WriteLine(
                $"play   {output.Provider}:{output.Id}  {output.Name}{(output.IsDefault ? " (default)" : "")}"
            );
        }
    }

    /// <summary>Connects an input to an output on this machine, with no network between.</summary>
    /// <param name="command">The command line.</param>
    /// <param name="target">The output: a provider, and a name after a colon.</param>
    /// <param name="services">The media services.</param>
    /// <param name="log">Where the command reports.</param>
    /// <param name="stop">Ends the command.</param>
    /// <returns>A task that completes once the command ended.</returns>
    public static async Task FeedAsync(
        CommandLine command,
        string target,
        IServiceProvider services,
        ILogger log,
        CancellationToken stop
    )
    {
        MediaDevices devices = services.GetRequiredService<MediaDevices>();
        int colon = target.IndexOf(':', StringComparison.Ordinal);
        // ! This command is parsed only with a video input.
        using IVideoInput input = await devices.OpenVideoInputAsync(
            command.Video!,
            command.Capture,
            stop
        );
        using IVideoOutput output = await devices.CreateVideoOutputAsync(
            colon < 0 ? target : target[..colon],
            colon < 0 ? "StreamTransport" : target[(colon + 1)..],
            stop
        );
        using (services.GetRequiredService<MediaCodecRegistry>().Route(input, output))
        {
            LogFeeding(log, input.Info.Name, output.Name);
            TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using (stop.Register(() => stopped.TrySetResult()))
            {
                await stopped.Task;
            }
        }
    }

    /// <summary>Publishes to a WHIP endpoint or plays from a WHEP one.</summary>
    /// <param name="command">The command line.</param>
    /// <param name="endpoint">The endpoint.</param>
    /// <param name="endpoints">What is sent, or where what arrives goes.</param>
    /// <param name="sessions">Makes the session.</param>
    /// <param name="log">Where the command reports.</param>
    /// <param name="stop">Ends the command.</param>
    /// <returns>A task that completes once the command ended.</returns>
    public static async Task HttpAsync(
        CommandLine command,
        Uri endpoint,
        Endpoints endpoints,
        IMediaSessionFactory sessions,
        ILogger log,
        CancellationToken stop
    )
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
                stop
            )
            : await WhepClient.PlayAsync(
                sessions,
                endpoint,
                endpoints.Media,
                command.Session,
                signaling,
                log,
                stop
            );
        await Task.WhenAll(
            ReportAsync(() => [media.Session], log, stop, endpoints.Analyzer),
            RestartAsync(() => [media.Session], command.RestartAfter, stop)
        );
    }

    /// <summary>Publishes to a relay's room or receives from it.</summary>
    /// <param name="command">The command line.</param>
    /// <param name="endpoints">What is sent, or where what arrives goes.</param>
    /// <param name="sessions">Makes the sessions.</param>
    /// <param name="loggers">Where the command and its sessions report.</param>
    /// <param name="log">The command's own log.</param>
    /// <param name="stop">Ends the command.</param>
    /// <returns>A task that completes once the command ended.</returns>
    public static async Task RoomAsync(
        CommandLine command,
        Endpoints endpoints,
        IMediaSessionFactory sessions,
        ILoggerFactory loggers,
        ILogger log,
        CancellationToken stop
    )
    {
        PeerRole role = command.Publish ? PeerRole.Publisher : PeerRole.Subscriber;
        await using RoomClient room = await RoomClient.ConnectAsync(
            command.Relay,
            new RoomCode(command.Room),
            role,
            command.Insecure,
            stop
        );

        LogInRoom(log, role, command.Room, command.Relay);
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
            await Task.WhenAll(
                ReportAsync(Running, log, stop),
                RestartAsync(Running, command.RestartAfter, stop)
            );

            IEnumerable<IMediaSession> Running() => publisher.Sessions.Select(s => s.Session);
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
            await Task.WhenAll(
                ReportAsync(Running, log, stop, endpoints.Analyzer),
                RestartAsync(Running, command.RestartAfter, stop)
            );

            IEnumerable<IMediaSession> Running() => subscriber.Session is { } s ? [s] : [];
        }
    }

    private static string Describe(VideoOutputState state) =>
        state == VideoOutputState.Ready ? "ready" : $"{state.Readiness}: {state.Reason}";

    // Once, when it is asked for.
    private static async Task RestartAsync(
        Func<IEnumerable<IMediaSession>> sessions,
        TimeSpan? after,
        CancellationToken stop
    )
    {
        if (after is not { } wait)
        {
            return;
        }

        try
        {
            await Task.Delay(wait, TimeProvider.System, stop);
            await Task.WhenAll(sessions().Select(s => s.RestartTransportAsync(stop)));
        }
        catch (OperationCanceledException)
        {
            // Deliberately not logged: Ctrl+C is how the command ends.
        }
    }

    // Every few seconds until Ctrl+C: each session's path and what it has sent and received.
    private static async Task ReportAsync(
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
                LogSession(
                    log,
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
                TestSignalMeasurement measured = analyzer.Measure();
                LogMeasurement(log, measured);
            }
        }
    }

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Feeding {Input} to {Output}; Ctrl+C stops."
    )]
    private static partial void LogFeeding(ILogger logger, string input, string output);

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Information,
        Message = "{Role} in room {Room} through {Relay}; Ctrl+C stops."
    )]
    private static partial void LogInRoom(ILogger logger, PeerRole role, string room, Uri relay);

    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Information,
        Message = "{State} over {Route}: sent {VideoSent} video, {AudioSent} audio; decoded {VideoDecoded} video, {AudioDecoded} audio; {Bitrate} kbit/s target; lip sync {LipSync}; audio output offset {AudioOffset} ms."
    )]
    private static partial void LogSession(
        ILogger logger,
        TransportState state,
        string route,
        long videoSent,
        long audioSent,
        long videoDecoded,
        long audioDecoded,
        long bitrate,
        string lipSync,
        double audioOffset
    );

    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Information,
        Message = "Test signal: {Measurement}."
    )]
    private static partial void LogMeasurement(ILogger logger, TestSignalMeasurement measurement);
}
