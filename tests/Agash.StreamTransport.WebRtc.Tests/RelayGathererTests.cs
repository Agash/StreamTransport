using System.Collections.Concurrent;
using System.Net;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Ice.Sockets;
using Agash.StreamTransport.WebRtc.Turn;
using Microsoft.Extensions.Time.Testing;

namespace Agash.StreamTransport.WebRtc.Tests;

// RFC 8445 section 5.1.1.2: a relay per TURN server and link. Two addresses of the loopback stand for two links; macOS
// has only the first of them.
[TestClass]
[OSCondition(OperatingSystems.Linux | OperatingSystems.Windows)]
public sealed class RelayGathererTests(TestContext context) : IDisposable
{
    private static readonly LocalLink _first = LocalLink.OnThisHost(IPAddress.Loopback);
    private static readonly LocalLink _second = LocalLink.OnThisHost(IPAddress.Parse("127.0.0.2"));

    // Nothing here has this address (RFC 5737), so binding it fails.
    private static readonly LocalLink _gone = LocalLink.OnThisHost(IPAddress.Parse("192.0.2.1"));

    private readonly BlockingCollection<TurnAllocation> _relays = [];
    private readonly RecordingLogs _logs = new();
    private readonly FakeTimeProvider _time = new();

    [TestMethod]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task Start_TwoLinks_GivesARelayFromEach()
    {
        await using var server = new TestTurnServer(IPAddress.Loopback);
        RelayGatherer gatherer = Gatherer(server, _first, _second);

        Start(gatherer);

        Assert.AreEqual(_first.Address, Next().ClientAddress);
        Assert.AreEqual(_second.Address, Next().ClientAddress);
    }

    [TestMethod]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task Start_TheFirstLinkIsGone_TheSecondGivesTheRelayAndEndsGathering()
    {
        await using var server = new TestTurnServer(IPAddress.Loopback);
        RelayGatherer gatherer = Gatherer(server, _gone, _second);
        Task settled = Settled(gatherer);

        Start(gatherer);
        await settled;

        Assert.AreEqual(_second.Address, Next().ClientAddress);
        Assert.IsFalse(gatherer.IsGathering);
    }

    [TestMethod]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task Start_TheServerRefuses_TheOtherLinkDoesNotAskItAgain()
    {
        await using var server = new TestTurnServer(IPAddress.Loopback);
        RelayGatherer gatherer = Gatherer(server, "wrong", _first, _second);
        Task settled = Settled(gatherer);

        Start(gatherer);
        await settled;

        Assert.AreEqual(2, server.AllocateRequests, "the challenge answered once, then refused");
        Assert.IsEmpty(_relays);
    }

    [TestMethod]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task Start_TheFirstLinkGetsNoAnswer_TheSecondStartsAfterTheHeadStart()
    {
        await using var server = new TestTurnServer(IPAddress.Loopback);
        server.Ignored = _first.Address;
        RelayGatherer gatherer = Gatherer(server, _first, _second);
        Task settled = Settled(gatherer);

        Start(gatherer);
        _time.Advance(RelayGatherer.HeadStart - TimeSpan.FromMilliseconds(1));
        Assert.IsTrue(gatherer.IsGathering);
        Assert.AreEqual(0, server.AllocateRequests);
        _time.Advance(TimeSpan.FromMilliseconds(1));
        await settled;

        Assert.AreEqual(_second.Address, Next().ClientAddress);
    }

    [TestMethod]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task Start_WhileARelayIsAskedFor_DoesNotAskTwice()
    {
        await using var server = new TestTurnServer(IPAddress.Loopback);
        server.Ignored = _first.Address;
        RelayGatherer gatherer = Gatherer(server, _first);

        Start(gatherer);
        Start(gatherer);
        await server.IgnoredOne;
        server.Ignored = null;
        _time.Advance(TimeSpan.FromMilliseconds(500)); // RFC 8489 section 6.2.1: the first retransmission.

        Assert.AreEqual(_first.Address, Next().ClientAddress);
        Assert.AreEqual(2, server.AllocateRequests, "one allocation: challenged, then granted");
    }

    [TestMethod]
    [Timeout(10_000, CooperativeCancellation = true)]
    public async Task Start_NoLinkReachesTheServer_SaysSo()
    {
        await using var server = new TestTurnServer(IPAddress.Loopback);
        RelayGatherer gatherer = Gatherer(server);
        Task settled = Settled(gatherer);

        Start(gatherer);
        await settled;

        Assert.Contains("No link of this host", _logs.Messages.Single());
    }

    public void Dispose()
    {
        foreach (TurnAllocation relay in _relays)
        {
            relay.Dispose();
        }

        _relays.Dispose();
        _logs.Dispose();
    }

    private static Task Settled(RelayGatherer gatherer)
    {
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gatherer.Settled += (_, _) => settled.TrySetResult();
        return settled.Task;
    }

    private RelayGatherer Gatherer(TestTurnServer server, params LocalLink[] links) =>
        Gatherer(server, TestTurnServer.Password, links);

    private RelayGatherer Gatherer(TestTurnServer server, string password, params LocalLink[] links)
    {
        RelayGatherer gatherer = new(
            (_, taken) => [.. links.Where(l => !taken.Contains(l.Address))],
            _time,
            WebRtcMetrics.For(meterFactory: null),
            _logs
        );
        gatherer.Add(
            new TurnServer(
                "127.0.0.1",
                server.UdpEndPoint.Port,
                TurnTransport.Udp,
                TestTurnServer.Username,
                password
            )
        );
        return gatherer;
    }

    private void Start(RelayGatherer gatherer) =>
        gatherer.Start(
            Array.Empty<TurnAllocation>().ToLookup(r => r.Server, r => r.ClientAddress),
            generation: 0,
            relay => _relays.Add(relay, context.CancellationToken),
            context.CancellationToken
        );

    private TurnAllocation Next()
    {
        TurnAllocation relay = _relays.Take(context.CancellationToken);
        relay.Dispose();
        return relay;
    }
}
