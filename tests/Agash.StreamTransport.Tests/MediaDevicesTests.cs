using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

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
            Failure = new IOException("The device is busy."),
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

    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task GetVideoInputs_AProviderHangs_ListsTheOthersAndDoesNotAskItAgain()
    {
        FakeTimeProvider time = new();
        using HangingVideoProvider hanging = new();
        FakeVideoProvider working = new("cams", 50, [("Desk", MediaInputKind.Camera, null)]);
        MediaDevices devices = new([hanging, working], [], [], [], timeProvider: time);

        Task<ImmutableArray<VideoInputInfo>> first = devices.GetVideoInputsAsync(
            TestContext.CancellationToken
        );
        time.Advance(TimeSpan.FromSeconds(10));
        ImmutableArray<VideoInputInfo> listed = await first;
        ImmutableArray<VideoInputInfo> again = await devices.GetVideoInputsAsync(
            TestContext.CancellationToken
        );

        Assert.AreEqual("Desk", listed.Single().Name);
        Assert.AreEqual("Desk", again.Single().Name);
        Assert.IsLessThanOrEqualTo(1, hanging.Asked);

        hanging.Answer();
        await hanging.Answered.WaitAsync(TestContext.CancellationToken);
    }

    [TestMethod]
    public async Task GetVideoInputs_ADeviceThisProcessWritesTo_IsLeftOutUntilItCloses()
    {
        const string Key = "/dev/video-written";
        MediaDevices devices = Devices(
            new FakeVideoProvider("native", 100, [("Cam", MediaInputKind.Camera, Key)]),
            new FakeVideoProvider("graph", 50, [("Graph", MediaInputKind.Camera, Key)])
        );

        using (WrittenDevices.Add(Key))
        {
            using (WrittenDevices.Add(Key))
            {
                // Two writers, of which the first to leave changes nothing.
            }

            Assert.IsEmpty(await devices.GetVideoInputsAsync(TestContext.CancellationToken));
            _ = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                devices.OpenVideoInputAsync("Cam", cancellationToken: TestContext.CancellationToken)
            );
        }

        Assert.HasCount(1, await devices.GetVideoInputsAsync(TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task OpenVideoInput_TheUserRefused_SaysSoAndAsksNoOtherProvider()
    {
        FakeVideoProvider fallback = new("fallback", 50, [("Cam", MediaInputKind.Camera, null)]);
        MediaDevices devices = Devices(
            new FakeVideoProvider("native", 100, [("Cam", MediaInputKind.Camera, null)])
            {
                Failure = new UnauthorizedAccessException(),
            },
            fallback
        );

        _ = await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
            devices.OpenVideoInputAsync("Cam", cancellationToken: TestContext.CancellationToken)
        );

        Assert.AreEqual(0, fallback.Opened);
    }

    [TestMethod]
    public async Task GetVideoOutputState_AsksTheNamedProvider()
    {
        var missing = VideoOutputState.NeedsSetup(VideoOutputReason.DriverNotLoaded);
        VideoOutputInfo device = new("loop", "/dev/video9", "Studio", missing);
        MediaDevices devices = new(
            [],
            [],
            [
                new FakeVideoOutputProvider(),
                new FakeVideoOutputProvider("loop") { State = missing, Outputs = [device] },
            ],
            []
        );

        Assert.AreEqual(
            missing,
            await devices.GetVideoOutputStateAsync("LOOP", TestContext.CancellationToken)
        );
        Assert.AreEqual(
            VideoOutputState.Ready,
            await devices.GetVideoOutputStateAsync("ndi", TestContext.CancellationToken)
        );
        Assert.AreSequenceEqual(
            [device],
            [.. await devices.GetVideoOutputsAsync(TestContext.CancellationToken)]
        );
        _ = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            devices.GetVideoOutputStateAsync("nothing", TestContext.CancellationToken)
        );
    }

    [TestMethod]
    public async Task GetVideoOutputState_AProviderFails_GivesNoAnswer()
    {
        MediaDevices devices = new([], [], [new FakeVideoOutputProvider { State = null }], []);

        Assert.AreEqual(
            VideoOutputState.NeedsSetup(VideoOutputReason.NoAnswer),
            await devices.GetVideoOutputStateAsync("ndi", TestContext.CancellationToken)
        );
    }

    [TestMethod]
    public void GetMicrophone_ComesFromTheFirstProviderThatMakesOne()
    {
        MediaDevices devices = new([], [], [], [new PlainSpeakers(), new Microphones()]);

        Assert.AreEqual(
            new AudioOutputInfo("mics", "mic:Studio", "Studio") { RecordingName = "Studio" },
            devices.GetMicrophone("Studio")
        );
        Assert.IsNull(new MediaDevices([], [], [], [new PlainSpeakers()]).GetMicrophone("Studio"));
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
        public Exception? Failure { get; init; }

        public int Opened { get; private set; }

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
        )
        {
            Opened++;
            return Failure is null
                ? ValueTask.FromResult<IVideoInput>(new VideoInput(new NoFrames(), input))
                : throw Failure;
        }
    }

    // A driver that holds the calling thread, as a broken camera filter does.
    private sealed class HangingVideoProvider : IVideoInputProvider, IDisposable
    {
        private readonly ManualResetEventSlim _answers = new();
        private readonly TaskCompletionSource _answered = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private int _asked;

        public int Asked => Volatile.Read(ref _asked);

        public Task Answered => _answered.Task;

        public string Name => "hangs";

        public int Rank => 100;

        public void Answer() => _answers.Set();

        public void Dispose() => _answers.Dispose();

        public ValueTask<ImmutableArray<VideoInputInfo>> GetInputsAsync(
            CancellationToken cancellationToken
        )
        {
            _ = Interlocked.Increment(ref _asked);
            _answers.Wait(CancellationToken.None);
            _answered.SetResult();
            return ValueTask.FromResult<ImmutableArray<VideoInputInfo>>([]);
        }

        public ValueTask<IVideoInput> OpenAsync(
            VideoInputInfo input,
            VideoInputRequest request,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();
    }

    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "Goes to the caller, which disposes it."
    )]
    [SuppressMessage("Performance", "CA1812", Justification = "The container creates it.")]
    private sealed class FakeVideoOutputProvider(string name) : IVideoOutputProvider
    {
        public FakeVideoOutputProvider()
            : this("ndi") { }

        // What it answers; null when asking fails.
        public VideoOutputState? State { get; init; } = VideoOutputState.Ready;

        public ImmutableArray<VideoOutputInfo> Outputs { get; init; } = [];

        public string Name => name;

        public ValueTask<VideoOutputState> GetStateAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(State ?? throw new IOException("The driver is gone."));

        public ValueTask<ImmutableArray<VideoOutputInfo>> GetOutputsAsync(
            CancellationToken cancellationToken
        ) => ValueTask.FromResult(Outputs);

        public ValueTask<IVideoOutput> CreateAsync(
            string name,
            CancellationToken cancellationToken
        ) => ValueTask.FromResult<IVideoOutput>(new VideoOutput(new NullSink(), Name, name));
    }

    private class PlainSpeakers : IAudioOutputProvider
    {
        public virtual string Name => "speakers";

        public ValueTask<ImmutableArray<AudioOutputInfo>> GetOutputsAsync(
            CancellationToken cancellationToken
        ) => ValueTask.FromResult<ImmutableArray<AudioOutputInfo>>([]);

        public virtual AudioOutputInfo? GetMicrophone(string name) => null;

        public ValueTask<IAudioOutput> CreateAsync(
            string? name,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();
    }

    private sealed class Microphones : PlainSpeakers
    {
        public override string Name => "mics";

        public override AudioOutputInfo? GetMicrophone(string name) =>
            new(Name, $"mic:{name}", name) { RecordingName = name };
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
