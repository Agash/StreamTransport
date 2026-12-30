using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.DependencyInjection;

namespace Agash.StreamTransport.Tests;

[TestClass]
public sealed class MediaDevicesTests
{
    public TestContext TestContext { get; set; }

    [TestMethod]
    public async Task HostProvider_RegisteredInDi_IsListedAndOpenedBySpec()
    {
        ServiceCollection services = new();
        services.AddStreamTransport().AddStreamTransportWebRtc();
        services.AddSingleton<IVideoInputProvider>(
            new FakeVideoProvider("ndi", 10, [("Studio A", MediaInputKind.Network, null)])
        );
        services.AddSingleton<IVideoOutputProvider, FakeVideoOutputProvider>();
        await using ServiceProvider provider = services.BuildServiceProvider();
        MediaDevices devices = provider.GetRequiredService<MediaDevices>();

        ImmutableArray<VideoInputInfo> inputs = await devices.GetVideoInputsAsync(
            TestContext.CancellationToken
        );
        using IVideoInput opened = await devices.OpenVideoInputAsync(
            "ndi:Studio A",
            cancellationToken: TestContext.CancellationToken
        );
        using IVideoOutput output = await devices.CreateVideoOutputAsync(
            "ndi",
            "Guest",
            TestContext.CancellationToken
        );

        Assert.IsTrue(inputs.Any(static i => i.Provider == "ndi" && i.Name == "Studio A"));
        Assert.IsTrue(
            inputs.Any(static i => i.Provider == "test"),
            "the test signal is registered too"
        );
        Assert.AreEqual("Studio A", opened.Info.Name);
        Assert.AreEqual("Guest", output.Name);
    }

    [TestMethod]
    public async Task OpenVideoInput_ByKindNameOrProvider_FindsTheInput()
    {
        MediaDevices devices = Devices(
            new FakeVideoProvider(
                "cams",
                100,
                [("Desk", MediaInputKind.Camera, null), ("Overhead", MediaInputKind.Camera, null)]
            ),
            new FakeVideoProvider("apps", 50, [("OBS", MediaInputKind.Application, null)])
        );

        using IVideoInput byKind = await devices.OpenVideoInputAsync(
            "camera",
            cancellationToken: TestContext.CancellationToken
        );
        using IVideoInput byName = await devices.OpenVideoInputAsync(
            "overhead",
            cancellationToken: TestContext.CancellationToken
        );
        using IVideoInput byProvider = await devices.OpenVideoInputAsync(
            "apps",
            cancellationToken: TestContext.CancellationToken
        );

        Assert.AreEqual("Desk", byKind.Info.Name);
        Assert.AreEqual("Overhead", byName.Info.Name);
        Assert.AreEqual("OBS", byProvider.Info.Name);
    }

    [TestMethod]
    public async Task OpenVideoInput_ByPublishedName_FindsTheInput()
    {
        MediaDevices devices = Devices(
            new FakeVideoProvider(
                "apps",
                50,
                [
                    ("OBS (Guest)", MediaInputKind.Application, null),
                    ("OBS (Host)", MediaInputKind.Application, null),
                ]
            )
            {
                Published = { ["OBS (Guest)"] = "Guest", ["OBS (Host)"] = "Host" },
            }
        );

        using IVideoInput opened = await devices.OpenVideoInputAsync(
            "apps:host",
            cancellationToken: TestContext.CancellationToken
        );

        Assert.AreEqual("OBS (Host)", opened.Info.Name);
    }

    [TestMethod]
    public async Task OneDevice_TwoProviders_IsListedOnceByTheBest()
    {
        MediaDevices devices = Devices(
            new FakeVideoProvider("native", 100, [("Cam", MediaInputKind.Camera, "/dev/video0")]),
            new FakeVideoProvider(
                "graph",
                50,
                [("Cam (graph)", MediaInputKind.Camera, "/dev/video0")]
            ),
            new FakeVideoProvider("fallback", 10, [("Cam", MediaInputKind.Camera, null)])
        );

        ImmutableArray<VideoInputInfo> inputs = await devices.GetVideoInputsAsync(
            TestContext.CancellationToken
        );

        Assert.HasCount(1, inputs);
        Assert.AreEqual("native", inputs[0].Provider);
    }

    [TestMethod]
    public async Task Open_FailingProvider_FallsBackToTheNextThatHasTheDevice()
    {
        var native = new FakeVideoProvider(
            "native",
            100,
            [("Cam", MediaInputKind.Camera, "/dev/video0")]
        )
        {
            Fails = true,
        };
        var fallback = new FakeVideoProvider(
            "fallback",
            10,
            [("Cam", MediaInputKind.Camera, null)]
        );
        MediaDevices devices = Devices(native, fallback);

        using IVideoInput opened = await devices.OpenVideoInputAsync(
            "Cam",
            cancellationToken: TestContext.CancellationToken
        );

        Assert.AreEqual("fallback", opened.Info.Provider);
    }

    [TestMethod]
    public async Task Open_Unknown_Throws()
    {
        MediaDevices devices = Devices(
            new FakeVideoProvider("cams", 100, [("Desk", MediaInputKind.Camera, null)])
        );

        _ = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            devices.OpenVideoInputAsync("nothing", cancellationToken: TestContext.CancellationToken)
        );
    }

    [TestMethod]
    public void Choose_PrefersTheRequestedSizeThenRateThenCheapFormat()
    {
        ImmutableArray<VideoInputMode> modes =
        [
            new(PixelFormat.Yuy2, new VideoSize(1920, 1080), 30),
            new(PixelFormat.Nv12, new VideoSize(1920, 1080), 30),
            new(PixelFormat.Nv12, new VideoSize(1920, 1080), 60),
            new(PixelFormat.Yuy2, new VideoSize(1280, 720), 60),
        ];

        Assert.AreEqual(modes[2], new VideoInputRequest().Choose(modes));
        Assert.AreEqual(modes[1], new VideoInputRequest { FrameRate = 30 }.Choose(modes));
        Assert.AreEqual(
            modes[0],
            new VideoInputRequest { FrameRate = 30, PixelFormat = PixelFormat.Yuy2 }.Choose(modes)
        );
        Assert.AreEqual(
            modes[3],
            new VideoInputRequest { Size = new VideoSize(1280, 720) }.Choose(modes)
        );
    }

    private static MediaDevices Devices(params IVideoInputProvider[] providers) =>
        new(providers, [], [], []);

    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "Goes to the caller, which disposes it."
    )]
    private sealed class FakeVideoProvider(
        string name,
        int rank,
        (string Name, MediaInputKind Kind, string? Key)[] inputs
    ) : IVideoInputProvider
    {
        public bool Fails { get; init; }

        // The published name of an input, by its name.
        public Dictionary<string, string> Published { get; } = [];

        public string Name => name;

        public int Rank => rank;

        public ValueTask<ImmutableArray<VideoInputInfo>> GetInputsAsync(
            CancellationToken cancellationToken
        ) =>
            ValueTask.FromResult<ImmutableArray<VideoInputInfo>>([
                .. inputs.Select(i => new VideoInputInfo(name, i.Name, i.Name, i.Kind, [])
                {
                    DeviceKey = i.Key,
                    PublishedName = Published.GetValueOrDefault(i.Name),
                }),
            ]);

        public ValueTask<IVideoInput> OpenAsync(
            VideoInputInfo input,
            VideoInputRequest request,
            CancellationToken cancellationToken
        ) =>
            Fails
                ? throw new IOException("The device is busy.")
                : ValueTask.FromResult<IVideoInput>(new VideoInput(new NoFrames(), input));
    }

    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "Goes to the caller, which disposes it."
    )]
    [SuppressMessage("Performance", "CA1812", Justification = "The container creates it.")]
    private sealed class FakeVideoOutputProvider : IVideoOutputProvider
    {
        public string Name => "ndi";

        public ValueTask<IVideoOutput> CreateAsync(
            string name,
            CancellationToken cancellationToken
        ) => ValueTask.FromResult<IVideoOutput>(new VideoOutput(new NullSink(), Name, name));
    }

    private sealed class NoFrames : IVideoSource
    {
        public IDisposable Connect(IVideoFrameConsumer consumer, VideoConstraints constraints) =>
            new Nothing();
    }

    private sealed class NullSink : IVideoSink
    {
        public VideoConstraints Constraints { get; } = VideoConstraints.Cpu(PixelFormat.Nv12);

        public void OnFrame(in VideoFrame frame) { }
    }

    private sealed class Nothing : IDisposable
    {
        public void Dispose() { }
    }
}
