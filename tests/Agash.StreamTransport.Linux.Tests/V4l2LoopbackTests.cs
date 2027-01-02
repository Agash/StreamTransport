using Agash.StreamTransport.Linux.V4l2;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Linux.Tests;

/// <summary>
/// Writes to every free loopback device (<c>modprobe v4l2loopback exclusive_caps=1</c>) and reads it back as a call app
/// does. Skipped when none is free.
/// </summary>
[TestClass]
[OSCondition(OperatingSystems.Linux)]
public sealed class V4l2LoopbackTests
{
    private static readonly VideoSize _canvas = new(1920, 1080);

    private readonly V4l2VideoOutputProvider _provider = new();

    public TestContext TestContext { get; set; }

    [TestMethod]
    [TestCategory("Integration")]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task Output_ReadWhileThePictureChangesItsSize_StaysOneSize()
    {
        foreach (string path in await FreeDevicesAsync())
        {
            await ReadWhileThePictureChangesAsync(path);
        }
    }

    [TestMethod]
    [TestCategory("Integration")]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task Output_WhileOpen_IsInUseAndFreeAgainAfterwards()
    {
        foreach (string path in await FreeDevicesAsync())
        {
            using (await _provider.CreateAsync(path, TestContext.CancellationToken))
            {
                Assert.AreEqual(
                    VideoOutputState.NeedsSetup(VideoOutputReason.InUse),
                    await StateAsync(path),
                    path
                );
                VideoOutputUnavailableException refused =
                    await Assert.ThrowsExactlyAsync<VideoOutputUnavailableException>(async () =>
                        await _provider.CreateAsync(path, TestContext.CancellationToken)
                    );
                Assert.AreEqual(VideoOutputReason.InUse, refused.Reason);
            }

            Assert.AreEqual(VideoOutputState.Ready, await StateAsync(path), path);
        }
    }

    private static void Send(IVideoOutput output, VideoSize size)
    {
        PixelFormat format = output.Constraints.PixelFormats[0];
        output.OnFrame(
            new VideoFrame(
                new CpuImage(PlaneLayout.Packed(format, size)),
                new VideoFormat(format, size.Width, size.Height),
                MediaTimestamp.Captured(MediaClock.System.Now),
                new byte[PlaneLayout.PackedSize(format, size)]
            )
        );
    }

    private async Task ReadWhileThePictureChangesAsync(string path)
    {
        using IVideoOutput output = await _provider.CreateAsync(
            path,
            TestContext.CancellationToken
        );
        VideoSize canvas = output.Constraints.Canvas ?? _canvas;
        V4l2VideoInputProvider cameras = new();
        VideoInputInfo camera = (
            await cameras.GetInputsAsync(TestContext.CancellationToken)
        ).Single(input => input.DeviceKey == output.Name);
        using IVideoInput input = await cameras.OpenAsync(
            camera,
            new VideoInputRequest(),
            TestContext.CancellationToken
        );
        Reader reader = new();
        using IDisposable connection = input.Connect(
            reader,
            VideoConstraints.Cpu(output.Constraints.PixelFormats[0])
        );

        VideoSize tall = output.Constraints.Fit(new VideoSize(1080, 1920));
        using PeriodicTimer period = new(TimeSpan.FromMilliseconds(33), TimeProvider.System);
        for (
            int frame = 0;
            !reader.Done.IsCompleted
                && await period.WaitForNextTickAsync(TestContext.CancellationToken);
            frame++
        )
        {
            Send(output, frame % 20 < 10 ? canvas : tall);
        }

        Assert.AreEqual(canvas, await reader.Done);
    }

    // The kernel's test driver makes outputs too, which nobody reads back; only the module's devices have this attribute.
    private async Task<string[]> FreeDevicesAsync()
    {
        string[] free =
        [
            .. (await _provider.GetOutputsAsync(TestContext.CancellationToken))
                .Where(static device =>
                    device.State.Readiness == VideoOutputReadiness.Ready
                    && File.Exists(
                        $"/sys/class/video4linux/{Path.GetFileName(device.Id)}/max_openers"
                    )
                )
                .Select(static device => device.Id),
        ];
        if (free.Length == 0)
        {
            Assert.Inconclusive("No v4l2loopback device is free.");
        }

        return free;
    }

    private async Task<VideoOutputState> StateAsync(string path) =>
        (await _provider.GetOutputsAsync(TestContext.CancellationToken))
            .Single(device => device.Id == path)
            .State;

    // The size of thirty frames in a row, or a failure when one differs.
    private sealed class Reader : IVideoFrameConsumer
    {
        private readonly TaskCompletionSource<VideoSize> _done = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private VideoSize? _size;
        private int _frames;

        public Task<VideoSize> Done => _done.Task;

        public void OnFrame(in VideoFrame frame)
        {
            VideoSize size = new(frame.Format.VisibleRect.Width, frame.Format.VisibleRect.Height);
            if (size != (_size ??= size))
            {
                _ = _done.TrySetException(
                    new InvalidOperationException($"The picture went from {_size} to {size}.")
                );
            }
            else if (++_frames == 30)
            {
                _ = _done.TrySetResult(size);
            }
        }
    }
}
