using System.Collections.Immutable;
using Agash.StreamTransport.Linux.V4l2;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.Linux.Tests;

[TestClass]
[OSCondition(OperatingSystems.Linux)]
public sealed class V4l2OutputDevicesTests : IDisposable
{
    private const uint Both = FakeNodes.Capture | FakeNodes.Output;

    private readonly FakeNodes _nodes = new();

    public TestContext TestContext { get; set; }

    public void Dispose() => _nodes.Dispose();

    [TestMethod]
    public void List_ACameraAndALoopback_ListsTheLoopbackAlone()
    {
        _nodes.AddDevice(0, new V4l2Node(0, "uvcvideo", "Webcam", FakeNodes.Capture));
        _nodes.AddDevice(1, new V4l2Node(0, FakeNodes.Loopback, "Studio", FakeNodes.Output));

        VideoOutputInfo device = List().Single();

        Assert.AreEqual(
            new VideoOutputInfo("v4l2", _nodes.PathOf(1), "Studio", VideoOutputState.Ready),
            device
        );
    }

    [TestMethod]
    public void List_AnotherDriverThatTakesVideo_IsReady()
    {
        _nodes.AddDevice(0, new V4l2Node(0, "akvcam", "Virtual", FakeNodes.Output));

        Assert.AreEqual(VideoOutputState.Ready, List().Single().State);
    }

    [TestMethod]
    public void List_ExclusiveDeviceThatOnlyCaptures_IsInUse()
    {
        _nodes.AddDevice(0, new V4l2Node(0, FakeNodes.Loopback, "Studio", FakeNodes.Capture));

        AssertInUse();
    }

    [TestMethod]
    [DataRow("state", "capture", true)]
    [DataRow("state", "output", false)]
    [DataRow("format", "NV12:1920x1080@30/1", true)]
    [DataRow("format", "", false)]
    public void List_SharedDevice_IsInUseWhileItsAttributesSaySo(
        string attribute,
        string value,
        bool inUse
    )
    {
        _nodes.AddDevice(
            0,
            new V4l2Node(0, FakeNodes.Loopback, "Studio", Both),
            (attribute, value)
        );

        Assert.AreEqual(
            inUse ? VideoOutputState.NeedsSetup(VideoOutputReason.InUse) : VideoOutputState.Ready,
            List().Single().State
        );
    }

    [TestMethod]
    public void List_StateSaysFree_AKeptFormatDoesNotCount()
    {
        _nodes.AddDevice(
            0,
            new V4l2Node(0, FakeNodes.Loopback, "Studio", Both),
            ("state", "output"),
            ("format", "NV12:1920x1080@30/1")
        );

        Assert.AreEqual(VideoOutputState.Ready, List().Single().State);
    }

    [TestMethod]
    [DataRow(13, VideoOutputReason.NoAccess)]
    [DataRow(1, VideoOutputReason.NoAccess)]
    [DataRow(16, VideoOutputReason.InUse)]
    [DataRow(5, VideoOutputReason.NoAnswer)]
    public void List_LoopbackThatCannotBeOpened_IsListedWithTheReason(
        int error,
        VideoOutputReason reason
    )
    {
        _nodes.AddDevice(
            0,
            new V4l2Node(error, string.Empty, string.Empty, 0),
            ("max_openers", "10"),
            ("name", "Studio")
        );

        VideoOutputInfo device = List().Single();

        Assert.AreEqual("Studio", device.Name);
        Assert.AreEqual(VideoOutputState.NeedsSetup(reason), device.State);
    }

    [TestMethod]
    public void List_AnUnknownNodeThatCannotBeOpened_IsLeftOut()
    {
        _nodes.AddDevice(0, new V4l2Node(13, string.Empty, string.Empty, 0), ("name", "Webcam"));

        Assert.IsEmpty(List());
    }

    [TestMethod]
    public void List_DevicesOfOneName_AreToldApartInTheOrderOfTheirNumbers()
    {
        _nodes.AddDevice(10, new V4l2Node(0, FakeNodes.Loopback, "Studio", FakeNodes.Output));
        _nodes.AddDevice(2, new V4l2Node(0, FakeNodes.Loopback, "Studio", FakeNodes.Output));
        _nodes.AddDevice(3, new V4l2Node(0, FakeNodes.Loopback, "Other", FakeNodes.Output));

        Assert.AreSequenceEqual(
            [$"Studio ({_nodes.PathOf(2)})", "Other", $"Studio ({_nodes.PathOf(10)})"],
            [.. List().Select(static device => device.Name)]
        );
    }

    [TestMethod]
    public void StateOf_NothingInstalled_AsksForTheDriver()
    {
        _nodes.InstallModules("kernel/drivers/media/v4l2-core/videodev.ko.zst");

        AssertState(VideoOutputReason.DriverNotInstalled);
    }

    [TestMethod]
    [DataRow("updates/dkms/v4l2loopback.ko.zst")]
    [DataRow("extra/v4l2loopback.ko.xz")]
    [DataRow("v4l2loopback.ko")]
    public void StateOf_InstalledModule_AsksToLoadIt(string file)
    {
        _nodes.InstallModules("kernel/drivers/media/v4l2-core/videodev.ko", file);

        AssertState(VideoOutputReason.DriverNotLoaded);
    }

    [TestMethod]
    public void StateOf_LoadedModuleWithoutADevice_SaysSo()
    {
        _nodes.InstallModules("updates/v4l2loopback.ko");
        _nodes.LoadModule();

        AssertState(VideoOutputReason.NoDevice);
    }

    [TestMethod]
    public void StateOf_OneFreeDeviceAmongOthers_IsReady()
    {
        _nodes.AddDevice(0, new V4l2Node(0, FakeNodes.Loopback, "Taken", FakeNodes.Capture));
        _nodes.AddDevice(1, new V4l2Node(0, FakeNodes.Loopback, "Free", FakeNodes.Output));

        Assert.AreEqual(VideoOutputState.Ready, Devices().StateOf(List()));
    }

    [TestMethod]
    public void StateOf_OnlyDevicesOutOfReach_SaysWhy()
    {
        _nodes.AddDevice(0, new V4l2Node(13, string.Empty, string.Empty, 0), ("max_openers", "10"));

        AssertState(VideoOutputReason.NoAccess);
    }

    private void AssertInUse()
    {
        Assert.AreEqual(
            VideoOutputState.NeedsSetup(VideoOutputReason.InUse),
            List().Single().State
        );
        AssertState(VideoOutputReason.InUse);
    }

    private void AssertState(VideoOutputReason reason) =>
        Assert.AreEqual(VideoOutputState.NeedsSetup(reason), Devices().StateOf(List()));

    private V4l2OutputDevices Devices() => new(_nodes.Root, _nodes, NullLogger.Instance);

    private ImmutableArray<VideoOutputInfo> List() =>
        Devices().List("v4l2", TestContext.CancellationToken);
}
