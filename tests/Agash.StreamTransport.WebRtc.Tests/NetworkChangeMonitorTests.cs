using System.Net;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Tests;

[TestClass]
public sealed class NetworkChangeMonitorTests
{
    [TestMethod]
    public void Start_OnThisSystem_ListensWithoutAComplaint()
    {
        using RecordingLogs logs = new();
        using NetworkChangeMonitor monitor = new(logs.CreateLogger<NetworkChangeMonitor>());

        monitor.Start();

        Assert.IsEmpty(logs.Messages);
        Assert.IsTrue(
            monitor.Current.Any(static network => network.Addresses.Contains(IPAddress.Loopback)),
            "the loopback interface is missing"
        );
    }

    [TestMethod]
    public void Dispose_WhileListening_CanStartAgain()
    {
        using NetworkChangeMonitor monitor = new();
        monitor.Start();

        monitor.Dispose();
        monitor.Start();

        Assert.IsNotEmpty(monitor.Current);
    }
}
