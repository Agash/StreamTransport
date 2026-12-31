using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using Agash.StreamTransport.AspNetCore;
using Agash.StreamTransport.Http;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.TestSignal;
using Agash.StreamTransport.WebRtc;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Tests;
using Agash.StreamTransport.WebRtc.Transport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Agash.StreamTransport.Tests;

// A WHIP publisher moving to another network while it publishes: the signalling is real HTTP against an
// ASP.NET Core host, and the media runs on an in-memory network whose interfaces the test changes.
[TestClass]
public sealed class WhipMobilityTests
{
    private static readonly IPAddress _wifi = IPAddress.Parse("10.0.0.1");
    private static readonly IPAddress _cellular = IPAddress.Parse("10.1.0.1");
    private static readonly IPAddress _server = IPAddress.Parse("10.0.0.2");

    // Consent that lapses in a second and a half, so an outage outlasts it quickly.
    private static readonly IceTimings _quickConsent = IceTimings.Default with
    {
        ConsentTimeout = TimeSpan.FromMilliseconds(1500),
        ConsentInterval = TimeSpan.FromMilliseconds(200),
        WeakPingInterval = TimeSpan.FromMilliseconds(200),
        ReceivingTimeout = TimeSpan.FromMilliseconds(500),
    };

    public TestContext TestContext { get; set; }

    // Wi-Fi goes and a modem comes up in one change, as when a backpack leaves a venue's network: the
    // publisher binds the modem, sends its candidate to the server by PATCH, and media carries on there.
    [TestMethod]
    [Timeout(90_000, CooperativeCancellation = true)]
    public async Task Publisher_OnANewInterface_PatchesItsCandidate_AndKeepsMediaFlowing()
    {
        InMemoryIceNetwork network = new();
        HashSet<IPAddress> gone = [];
        network.Drop = (from, to, _) =>
        {
            lock (gone)
            {
                return gone.Contains(from.Address) || gone.Contains(to.Address);
            }
        };
        List<IPAddress> interfaces = [_wifi];
        IIceSocketFactory publisherSockets = network.Factory(() =>
        {
            lock (interfaces)
            {
                return [.. interfaces];
            }
        });
        using SimulatedNetworkMonitor monitor = new();
        TaskCompletionSource cellularPatched = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        AnalyzerWatch watch = new(new TestSignalAnalyzer());
        TestSignalAnalyzer analyzer = watch.Analyzer;

        await using WebApplication app = await StartAsync(monitor, web =>
        {
            web.Use(
                async (context, next) =>
                {
                    if (HttpMethods.IsPatch(context.Request.Method))
                    {
                        context.Request.EnableBuffering();
                        using StreamReader reader = new(context.Request.Body, leaveOpen: true);
                        string body = await reader.ReadToEndAsync(context.RequestAborted);
                        if (
                            body.Contains(
                                string.Create(CultureInfo.InvariantCulture, $" {_cellular} "),
                                StringComparison.Ordinal
                            )
                        )
                        {
                            _ = cellularPatched.TrySetResult();
                        }

                        context.Request.Body.Position = 0;
                    }

                    await next(context);
                }
            );
            web.MapWhip("/whip", (_, _) =>
                ValueTask.FromResult<HttpMediaSetup?>(
                    new HttpMediaSetup(
                        new MediaEndpoints { VideoSink = watch.WrapVideo() },
                        Options(network.Factory(_server))
                    )
                )
            );
        });

        TestSignalGenerator generator = new();
        using IVideoInput video = await new TestSignalVideoInputProvider(generator).OpenAsync(
            new VideoInputInfo("test", "signal", "Test signal", MediaInputKind.Generated, []),
            new VideoInputRequest { Size = new VideoSize(320, 240), FrameRate = 30 },
            CancellationToken.None
        );
        HttpMediaSession publishing = await WhipClient.PublishAsync(
            app.Services.GetRequiredService<IMediaSessionFactory>(),
            new Uri(Address(app), "/whip"),
            new MediaEndpoints { VideoSource = video },
            Options(publisherSockets),
            cancellationToken: TestContext.CancellationToken
        );
        await using (publishing)
        {
            await publishing.Session.Connected.WaitAsync(
                TimeSpan.FromSeconds(20),
                TimeProvider.System,
                TestContext.CancellationToken
            );
            await watch.UntilAsync(
                m => m.Frames >= 30,
                TimeSpan.FromSeconds(30),
                TestContext.CancellationToken
            );

            lock (interfaces)
            {
                interfaces.Clear();
                interfaces.Add(_cellular);
            }

            lock (gone)
            {
                _ = gone.Add(_wifi);
            }

            monitor.Change();

            await cellularPatched.Task.WaitAsync(
                TimeSpan.FromSeconds(20),
                TimeProvider.System,
                TestContext.CancellationToken
            );

            int atChange = analyzer.Measure().Frames;
            await watch.UntilAsync(
                m => m.Frames >= atChange + 60,
                TimeSpan.FromSeconds(30),
                TestContext.CancellationToken
            );
            Assert.AreEqual(TransportState.Connected, publishing.Session.State);
            Assert.IsEmpty(
                network.BoundOn(_wifi),
                "the socket on the network that went is closed."
            );
        }
    }

    // An outage longer than consent spends the credentials (RFC 7675 section 5.1): the publisher restarts
    // ICE by PATCH, and once the network is back media carries on under the new credentials.
    [TestMethod]
    [Timeout(90_000, CooperativeCancellation = true)]
    public async Task Publisher_AfterAnOutageLongerThanConsent_RestartsAndCarriesOn()
    {
        InMemoryIceNetwork network = new();
        bool down = false;
        network.Drop = (_, _, _) => Volatile.Read(ref down);
        TaskCompletionSource restarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AnalyzerWatch watch = new(new TestSignalAnalyzer());
        using SimulatedNetworkMonitor monitor = new();
        await using WebApplication app = await StartAsync(monitor, web =>
        {
            web.Use(
                async (context, next) =>
                {
                    if (HttpMethods.IsPatch(context.Request.Method))
                    {
                        context.Request.EnableBuffering();
                        using StreamReader reader = new(context.Request.Body, leaveOpen: true);
                        string body = await reader.ReadToEndAsync(context.RequestAborted);
                        if (body.Contains("a=ice-ufrag:", StringComparison.Ordinal))
                        {
                            restarted.TrySetResult();
                        }

                        context.Request.Body.Position = 0;
                    }

                    await next(context);
                }
            );
            web.MapWhip("/whip", (_, _) =>
                ValueTask.FromResult<HttpMediaSetup?>(
                    new HttpMediaSetup(
                        new MediaEndpoints { VideoSink = watch.WrapVideo() },
                        Options(network.Factory(_server), _quickConsent)
                    )
                )
            );
        });

        TestSignalGenerator generator = new();
        using IVideoInput video = await new TestSignalVideoInputProvider(generator).OpenAsync(
            new VideoInputInfo("test", "signal", "Test signal", MediaInputKind.Generated, []),
            new VideoInputRequest { Size = new VideoSize(320, 240), FrameRate = 30 },
            CancellationToken.None
        );
        HttpMediaSession publishing = await WhipClient.PublishAsync(
            app.Services.GetRequiredService<IMediaSessionFactory>(),
            new Uri(Address(app), "/whip"),
            new MediaEndpoints { VideoSource = video },
            Options(network.Factory(_wifi), _quickConsent),
            cancellationToken: TestContext.CancellationToken
        );
        await using (publishing)
        {
            await publishing.Session.Connected.WaitAsync(
                TimeSpan.FromSeconds(20),
                TimeProvider.System,
                TestContext.CancellationToken
            );
            await watch.UntilAsync(
                m => m.Frames >= 30,
                TimeSpan.FromSeconds(30),
                TestContext.CancellationToken
            );

            Volatile.Write(ref down, true);
            await restarted.Task.WaitAsync(
                TimeSpan.FromSeconds(20),
                TimeProvider.System,
                TestContext.CancellationToken
            );
            Volatile.Write(ref down, false);

            int atRestart = watch.Analyzer.Measure().Frames;
            await watch.UntilAsync(
                m => m.Frames >= atRestart + 60,
                TimeSpan.FromSeconds(30),
                TestContext.CancellationToken
            );
            Assert.AreEqual(TransportState.Connected, publishing.Session.State);
        }
    }

    // The only address goes and its replacement comes a while later, as when a modem dials in again: nothing is encoded or
    // sent in between, signaling reaches nobody either, and the stream carries on from the new address.
    [TestMethod]
    [Timeout(90_000, CooperativeCancellation = true)]
    public async Task Publisher_WithoutAnyAddressForAWhile_SendsNothing_ThenCarriesOn()
    {
        InMemoryIceNetwork network = new();
        IPAddress[] addresses = [_wifi];
        bool dark = false;

        // Read on every call: the test changes them.
        IIceSocketFactory sockets = network.Factory(() => Volatile.Read(ref addresses));
        network.Drop = (from, to, _) =>
        {
            IPAddress[] here = [_server, .. Volatile.Read(ref addresses)];
            return Volatile.Read(ref dark)
                || !here.Contains(from.Address)
                || !here.Contains(to.Address);
        };
        AnalyzerWatch watch = new(new TestSignalAnalyzer());
        using SimulatedNetworkMonitor monitor = new();
        await using WebApplication app = await StartAsync(monitor, web =>
        {
            web.Use(
                async (context, next) =>
                {
                    if (Volatile.Read(ref addresses).Length == 0)
                    {
                        context.Abort();
                        return;
                    }

                    await next(context);
                }
            );
            web.MapWhip("/whip", (_, _) =>
                ValueTask.FromResult<HttpMediaSetup?>(
                    new HttpMediaSetup(
                        new MediaEndpoints { VideoSink = watch.WrapVideo() },
                        Options(network.Factory(_server))
                    )
                )
            );
        });
        using IVideoInput video = await new TestSignalVideoInputProvider(
            new TestSignalGenerator()
        ).OpenAsync(
            new VideoInputInfo("test", "signal", "Test signal", MediaInputKind.Generated, []),
            new VideoInputRequest { Size = new VideoSize(320, 240), FrameRate = 30 },
            CancellationToken.None
        );
        HttpMediaSession publishing = await WhipClient.PublishAsync(
            app.Services.GetRequiredService<IMediaSessionFactory>(),
            new Uri(Address(app), "/whip"),
            new MediaEndpoints { VideoSource = video },
            Options(sockets),
            cancellationToken: TestContext.CancellationToken
        );
        await using (publishing)
        {
            await watch.UntilAsync(
                m => m.Frames >= 30,
                TimeSpan.FromSeconds(30),
                TestContext.CancellationToken
            );
            TaskCompletionSource connected = new(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            publishing.Session.StateChanged += (_, state) =>
            {
                if (state == TransportState.Connected)
                {
                    _ = connected.TrySetResult();
                }
            };

            // The path goes quiet before the host says so: what is sent in between is lost.
            Volatile.Write(ref dark, true);
            await Task.Delay(
                TimeSpan.FromMilliseconds(300),
                TimeProvider.System,
                TestContext.CancellationToken
            );
            Volatile.Write(ref addresses, []);
            Volatile.Write(ref dark, false);
            monitor.Change();
            Assert.AreEqual(TransportState.Disconnected, publishing.Session.State);

            // One frame may be in the encoder.
            int sent = publishing.Session.Statistics.VideoFramesSent;
            await Task.Delay(
                TimeSpan.FromSeconds(1),
                TimeProvider.System,
                TestContext.CancellationToken
            );
            Assert.IsLessThanOrEqualTo(sent + 1, publishing.Session.Statistics.VideoFramesSent);

            long repeated = publishing.Session.Transport.RetransmissionsSent;
            Volatile.Write(ref addresses, [_cellular]);
            monitor.Change();
            await connected.Task.WaitAsync(
                TimeSpan.FromSeconds(20),
                TimeProvider.System,
                TestContext.CancellationToken
            );
            int resumed = watch.Analyzer.Measure().Frames;
            await watch.UntilAsync(
                m => m.Frames >= resumed + 30,
                TimeSpan.FromSeconds(20),
                TestContext.CancellationToken
            );
            Assert.AreEqual(
                repeated,
                publishing.Session.Transport.RetransmissionsSent,
                "what was lost before the gap is not repaired after it"
            );
        }
    }

    private static MediaSessionOptions Options(
        IIceSocketFactory sockets,
        IceTimings? timings = null
    ) =>
        new()
        {
            VideoCodecs = [VideoCodecId.H264],
            Transport = new WebRtcTransportOptions
            {
                SocketFactory = sockets,
                IceTimings = timings,
            },
        };

    private static async Task<WebApplication> StartAsync(
        INetworkMonitor monitor,
        Action<WebApplication> map
    )
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(monitor);
        builder
            .Services.AddStreamTransport()
            .AddStreamTransportWebRtc()
            .AddFFmpegCodecs()
            .AddOpusCodecs()
            .AddHttpMediaEndpoints();
        WebApplication app = builder.Build();
        map(app);
        await app.StartAsync();
        return app;
    }

    // ! The test fails here when there is none.
    private static Uri Address(WebApplication app) =>
        new(
            app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses.First()
        );

    // The host's interfaces as far as mobility is told: a change is whatever the test says it is.
    private sealed class SimulatedNetworkMonitor : INetworkMonitor
    {
        public event EventHandler<ImmutableArray<NetworkPathInfo>>? NetworksChanged;

        public ImmutableArray<NetworkPathInfo> Current { get; private set; } = [];

        public void Start() { }

        public void Change()
        {
            Current =
            [
                new NetworkPathInfo("wwan0", "wwan0", NetworkAdapterType.Cellular, [_cellular]),
            ];
            NetworksChanged?.Invoke(this, Current);
        }

        public void Dispose() { }
    }
}
