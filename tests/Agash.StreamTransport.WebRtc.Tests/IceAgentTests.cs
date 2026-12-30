using System.Net;
using System.Threading.Channels;
using Agash.StreamTransport.WebRtc.Ice;

namespace Agash.StreamTransport.WebRtc.Tests;

/// <summary>
/// The agent as a driver of its state machine: sockets, receive loops and its timer, over an
/// <see cref="InMemoryIceNetwork"/> on the system clock. The protocol itself is covered by
/// <see cref="IceMobilityTests"/>.
/// </summary>
[TestClass]
public sealed class IceAgentTests
{
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);

    public TestContext TestContext { get; set; }

    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task TwoAgents_Connect_AndCarryDataBothWays()
    {
        await using var agents = Agents.Start();
        await agents.BothConnectedAsync();

        byte[] payload = [0x10, 0x20, 0x30, 0x40]; // Not STUN, so surfaced as data.
        await agents.A.SendAsync(payload, cancellationToken: TestContext.CancellationToken);
        Assert.AreSequenceEqual(
            payload,
            await agents
                .ReceivedByB.ReadAsync(TestContext.CancellationToken)
                .AsTask()
                .WaitAsync(_patience, TimeProvider.System, TestContext.CancellationToken)
        );

        await agents.B.SendAsync(payload, cancellationToken: TestContext.CancellationToken);
        Assert.AreSequenceEqual(
            payload,
            await agents
                .ReceivedByA.ReadAsync(TestContext.CancellationToken)
                .AsTask()
                .WaitAsync(_patience, TimeProvider.System, TestContext.CancellationToken)
        );
        Assert.IsNotNull(agents.A.SelectedPath);
    }

    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task Connected_StaysConnectedPastManyConsentTimeouts()
    {
        IceTimings quick = IceTimings.Default with
        {
            ConsentInterval = TimeSpan.FromMilliseconds(100),
            WeakPingInterval = TimeSpan.FromMilliseconds(100),
            StandbyPingInterval = TimeSpan.FromMilliseconds(100),
            ConsentTimeout = TimeSpan.FromMilliseconds(600),
        };
        await using var agents = Agents.Start(quick);
        await agents.BothConnectedAsync();
        // ! The test fails here when there is none.
        IcePath path = agents.A.SelectedPath!.Value;
        TaskCompletionSource left = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agents.A.StateChanged += (_, s) => left.TrySetResult();
        agents.B.StateChanged += (_, s) => left.TrySetResult();

        // Five consent timeouts: a side whose checks went unanswered would have changed state by now.
        await Assert.ThrowsExactlyAsync<TimeoutException>(() =>
            left.Task.WaitAsync(
                quick.ConsentTimeout * 5,
                TimeProvider.System,
                TestContext.CancellationToken
            )
        );
        Assert.AreEqual(path, agents.A.SelectedPath);
        Assert.AreEqual(IceConnectionState.Connected, agents.B.State);
    }

    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task DataHandlerThatThrows_LosesThePacketNotTheSocket()
    {
        await using var agents = Agents.Start();
        await agents.BothConnectedAsync();
        int calls = 0;
        agents.B.DataReceived += (_, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw new InvalidOperationException("A malformed packet.");
            }
        };

        await agents.A.SendAsync(
            new byte[] { 0x10 },
            cancellationToken: TestContext.CancellationToken
        );
        await agents
            .ReceivedByB.ReadAsync(TestContext.CancellationToken)
            .AsTask()
            .WaitAsync(_patience, TimeProvider.System, TestContext.CancellationToken);
        byte[] second = [0x20];
        await agents.A.SendAsync(second, cancellationToken: TestContext.CancellationToken);

        Assert.AreSequenceEqual(
            second,
            await agents
                .ReceivedByB.ReadAsync(TestContext.CancellationToken)
                .AsTask()
                .WaitAsync(_patience, TimeProvider.System, TestContext.CancellationToken)
        );
    }

    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task DataReceived_FromSeveralSockets_IsRaisedOnePacketAtATime()
    {
        InMemoryIceNetwork network = new();
        IPAddress[] addresses = [IPAddress.Parse("10.0.0.1"), IPAddress.Parse("10.0.1.1")];
        await using IceAgent agent = new(
            IceCredentials.Generate(),
            IceRole.Controlled,
            socketFactory: network.Factory(addresses)
        );
        const int PerSocket = 100;
        int inside = 0;
        int overlapped = 0;
        int seen = 0;
        TaskCompletionSource all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.DataReceived += (_, _) =>
        {
            if (Interlocked.Increment(ref inside) > 1)
            {
                Interlocked.Increment(ref overlapped);
            }

            Thread.SpinWait(20_000);
            Interlocked.Decrement(ref inside);
            if (Interlocked.Increment(ref seen) == PerSocket * addresses.Length)
            {
                all.TrySetResult();
            }
        };
        agent.Start();

        // Both sockets carry packets at once, as the old path and a warm standby do around a switch.
        IPEndPoint peer = new(IPAddress.Parse("10.9.9.9"), 9);
        IPEndPoint[] sockets = [.. addresses.SelectMany(network.BoundOn)];
        Assert.HasCount(addresses.Length, sockets);
        foreach (IPEndPoint socket in sockets)
        {
            for (int i = 0; i < PerSocket; i++)
            {
                network.Inject(peer, socket, [0x10]);
            }
        }

        await all.Task.WaitAsync(_patience, TimeProvider.System, TestContext.CancellationToken);
        Assert.AreEqual(0, overlapped);
    }

    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task Restart_RebindsAndReconnectsUnderNewCredentials()
    {
        await using var agents = Agents.Start();
        await agents.BothConnectedAsync();
        // ! The test fails here when there is none.
        IPEndPoint before = agents.A.SelectedPath!.Value.Local;

        var fresh = IceCredentials.Generate();
        agents.A.Restart(fresh);
        agents.B.SetRemoteCredentials(fresh);
        await agents
            .AConnected.ReadAsync(TestContext.CancellationToken)
            .AsTask()
            .WaitAsync(_patience, TimeProvider.System, TestContext.CancellationToken);

        Assert.AreEqual(fresh, agents.A.LocalCredentials);
        Assert.AreNotEqual(before, LocalOf(agents.A), "the restart bound new sockets.");
        byte[] payload = [0x11];
        await agents.A.SendAsync(payload, cancellationToken: TestContext.CancellationToken);
        Assert.AreSequenceEqual(
            payload,
            await agents
                .ReceivedByB.ReadAsync(TestContext.CancellationToken)
                .AsTask()
                .WaitAsync(_patience, TimeProvider.System, TestContext.CancellationToken)
        );
    }

    [TestMethod]
    public async Task Restart_AfterClosing_BindsNothing()
    {
        InMemoryIceNetwork network = new();
        var address = IPAddress.Parse("10.0.0.1");
        IceAgent agent = new(
            IceCredentials.Generate(),
            IceRole.Controlling,
            socketFactory: network.Factory(address)
        );
        agent.Start();
        Assert.HasCount(1, network.BoundOn(address));
        await agent.DisposeAsync();

        agent.Restart(IceCredentials.Generate());

        Assert.IsEmpty(network.BoundOn(address));
    }

    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task Restart_KeepsMediaOnTheOldPath_UntilTheNewOneCarriesIt()
    {
        InMemoryIceNetwork network = new();
        await using var agents = Agents.Start(network: network);
        await agents.BothConnectedAsync();
        // ! The test fails here when there is none.
        IPEndPoint before = agents.A.SelectedPath!.Value.Local;

        // The peer has not had the new credentials yet, as while the restart offer is in flight: the
        // restarted checks cannot succeed, and media still has to get through both ways.
        var fresh = IceCredentials.Generate();
        agents.A.Restart(fresh);
        Assert.AreEqual(before, LocalOf(agents.A), "the old path is still the one in use.");
        byte[] payload = [0x12];
        await agents.A.SendAsync(payload, cancellationToken: TestContext.CancellationToken);
        Assert.AreSequenceEqual(
            payload,
            await agents
                .ReceivedByB.ReadAsync(TestContext.CancellationToken)
                .AsTask()
                .WaitAsync(_patience, TimeProvider.System, TestContext.CancellationToken)
        );
        await agents.B.SendAsync(payload, cancellationToken: TestContext.CancellationToken);
        Assert.AreSequenceEqual(
            payload,
            await agents
                .ReceivedByA.ReadAsync(TestContext.CancellationToken)
                .AsTask()
                .WaitAsync(_patience, TimeProvider.System, TestContext.CancellationToken)
        );

        agents.B.SetRemoteCredentials(fresh);
        await agents
            .AConnected.ReadAsync(TestContext.CancellationToken)
            .AsTask()
            .WaitAsync(_patience, TimeProvider.System, TestContext.CancellationToken);
        Assert.AreNotEqual(before, LocalOf(agents.A), "the restart moved to new sockets.");

        // Data over the new pair ends the overlap, and the old socket closes.
        await agents.B.SendAsync(payload, cancellationToken: TestContext.CancellationToken);
        _ = await agents
            .ReceivedByA.ReadAsync(TestContext.CancellationToken)
            .AsTask()
            .WaitAsync(_patience, TimeProvider.System, TestContext.CancellationToken);
        await network
            .WhenClosed(before)
            .WaitAsync(
                IceAgent.RestartOverlap + _patience,
                TimeProvider.System,
                TestContext.CancellationToken
            );
    }

    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task NetworkChange_BindsANewInterface_AndMovesOffOneThatWentAway()
    {
        var wifi = IPAddress.Parse("10.0.0.1");
        var cellular = IPAddress.Parse("10.1.0.1");
        List<IPAddress> interfaces = [wifi];
        HashSet<IPAddress> gone = [];
        InMemoryIceNetwork network = new()
        {
            Drop = (from, to, _) =>
            {
                lock (gone)
                {
                    return gone.Contains(from.Address) || gone.Contains(to.Address);
                }
            },
        };
        await using var agents = Agents.Start(
            network: network,
            addressesOfA: () =>
            {
                lock (interfaces)
                {
                    return [.. interfaces];
                }
            },
            addressesOfB: [IPAddress.Parse("10.0.0.2"), IPAddress.Parse("10.1.0.2")]
        );
        await agents.BothConnectedAsync();
        TaskCompletionSource aOnCellular = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource bOnCellular = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agents.A.SelectedPathChanged += (_, path) =>
        {
            if (path?.Local.Address.Equals(cellular) == true)
            {
                aOnCellular.TrySetResult();
            }
        };
        agents.B.SelectedPathChanged += (_, path) =>
        {
            if (path?.Remote.Address.Equals(cellular) == true)
            {
                bOnCellular.TrySetResult();
            }
        };
        List<IceCandidate> trickled = [];
        agents.A.LocalCandidateGathered += (_, c) =>
        {
            lock (trickled)
            {
                trickled.Add(c);
            }
        };

        // Wi-Fi goes and the modem comes up, one network change.
        lock (interfaces)
        {
            interfaces.Clear();
            interfaces.Add(cellular);
        }

        lock (gone)
        {
            gone.Add(wifi);
        }

        agents.A.TriggerRecovery();
        await aOnCellular.Task.WaitAsync(
            _patience,
            TimeProvider.System,
            TestContext.CancellationToken
        );

        lock (trickled)
        {
            Assert.IsTrue(
                trickled.Exists(c => c.Endpoint.Address.Equals(cellular)),
                "the new interface's candidate is raised for trickling."
            );
        }

        Assert.IsEmpty(
            network.BoundOn(wifi),
            "the socket on the address that went away is closed."
        );
        await bOnCellular.Task.WaitAsync(
            _patience,
            TimeProvider.System,
            TestContext.CancellationToken
        );

        await agents.A.SendAsync(
            new byte[] { 0x80, 2 },
            cancellationToken: TestContext.CancellationToken
        );
        await agents.B.SendAsync(
            new byte[] { 0x80, 3 },
            cancellationToken: TestContext.CancellationToken
        );
        await ReadTaggedAsync(agents.ReceivedByB, 2);
        await ReadTaggedAsync(agents.ReceivedByA, 3);
    }

    [TestMethod]
    public async Task Send_BeforeAPairIsSelected_IsDropped()
    {
        await using IceAgent agent = new(
            IceCredentials.Generate(),
            IceRole.Controlling,
            socketFactory: new InMemoryIceNetwork().Factory(IPAddress.Parse("10.0.0.1"))
        );

        await agent.SendAsync(
            new byte[] { 0x10 },
            cancellationToken: TestContext.CancellationToken
        );
        Assert.IsNull(agent.SelectedPath);
        Assert.AreEqual(IceConnectionState.New, agent.State);
    }

    private static IPEndPoint LocalOf(IceAgent agent)
    {
        IcePath? path = agent.SelectedPath;
        Assert.IsNotNull(path);
        return path.Value.Local;
    }

    // Reads until the datagram carrying the tag arrives.
    private static async Task ReadTaggedAsync(ChannelReader<byte[]> reader, byte tag)
    {
        byte[] datagram;
        do
        {
            datagram = await reader.ReadAsync().AsTask().WaitAsync(_patience, TimeProvider.System);
        } while (datagram[1] != tag);
    }

    // A controlling agent A and a controlled agent B trickling to each other, recording what they report.
    private sealed class Agents : IAsyncDisposable
    {
        private readonly Channel<byte[]> _receivedByA = Channel.CreateUnbounded<byte[]>();
        private readonly Channel<byte[]> _receivedByB = Channel.CreateUnbounded<byte[]>();
        private readonly Channel<bool> _aConnected = Channel.CreateUnbounded<bool>();
        private readonly Channel<bool> _bConnected = Channel.CreateUnbounded<bool>();

        private Agents(IceAgent a, IceAgent b)
        {
            A = a;
            B = b;
        }

        public IceAgent A { get; }

        public IceAgent B { get; }

        public ChannelReader<byte[]> ReceivedByA => _receivedByA.Reader;

        public ChannelReader<byte[]> ReceivedByB => _receivedByB.Reader;

        public ChannelReader<bool> AConnected => _aConnected.Reader;

        public static Agents Start(
            IceTimings? timings = null,
            InMemoryIceNetwork? network = null,
            Func<IEnumerable<IPAddress>>? addressesOfA = null,
            IPAddress[]? addressesOfB = null
        )
        {
            network ??= new();
            var credentialsA = IceCredentials.Generate();
            var credentialsB = IceCredentials.Generate();
            Agents agents = new(
                new IceAgent(
                    credentialsA,
                    IceRole.Controlling,
                    socketFactory: addressesOfA is null
                        ? network.Factory(IPAddress.Parse("10.0.0.1"))
                        : network.Factory(addressesOfA),
                    timings: timings
                ),
                new IceAgent(
                    credentialsB,
                    IceRole.Controlled,
                    socketFactory: network.Factory(addressesOfB ?? [IPAddress.Parse("10.0.0.2")])
                )
            );
            agents.A.LocalCandidateGathered += (_, item) => agents.B.AddRemoteCandidate(item);
            agents.B.LocalCandidateGathered += (_, item) => agents.A.AddRemoteCandidate(item);
            agents.A.SetRemoteCredentials(credentialsB);
            agents.B.SetRemoteCredentials(credentialsA);
            agents.A.SetRemoteOptions(IceOptions.Supported);
            agents.B.SetRemoteOptions(IceOptions.Supported);
            agents.A.DataReceived += (_, datagram) =>
                agents._receivedByA.Writer.TryWrite(datagram.Data.ToArray());
            agents.B.DataReceived += (_, datagram) =>
                agents._receivedByB.Writer.TryWrite(datagram.Data.ToArray());
            agents.A.StateChanged += (_, s) => Record(agents._aConnected, s);
            agents.B.StateChanged += (_, s) => Record(agents._bConnected, s);
            agents.A.Start();
            agents.B.Start();
            return agents;
        }

        public async Task BothConnectedAsync()
        {
            await _aConnected.Reader.ReadAsync().AsTask().WaitAsync(_patience, TimeProvider.System);
            await _bConnected.Reader.ReadAsync().AsTask().WaitAsync(_patience, TimeProvider.System);
        }

        public async ValueTask DisposeAsync()
        {
            await A.DisposeAsync();
            await B.DisposeAsync();
        }

        private static void Record(Channel<bool> connected, IceConnectionState state)
        {
            if (state == IceConnectionState.Connected)
            {
                _ = connected.Writer.TryWrite(item: true);
            }
        }
    }
}
