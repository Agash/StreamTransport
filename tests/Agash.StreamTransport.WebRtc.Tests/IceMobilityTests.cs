using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Agash.StreamTransport.WebRtc.Ice;

namespace Agash.StreamTransport.WebRtc.Tests;

/// <summary>
/// ICE connection, candidate switching and failover, with two state machines on an
/// <see cref="IceSwitchboard"/>. The machines run the production RFC timings; the switchboard jumps time
/// to each timeout, so a 30 s consent timeout runs instantly and the same way every time.
/// </summary>
[TestClass]
public sealed class IceMobilityTests
{
    private static readonly IceTimings _timings = IceTimings.Default;

    [TestMethod]
    public void TwoMachines_Connect_AndSelectAPairEachWay()
    {
        IceSwitchboard board = new();
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = Connect(
            board,
            [IPAddress.Parse("10.0.0.1")],
            [IPAddress.Parse("10.0.0.2")]
        );

        Assert.IsNotNull(a.Machine.Selected);
        Assert.IsNotNull(b.Machine.Selected);
        Assert.AreEqual(b.Endpoints[0], a.Machine.Selected.Value.Remote);
        Assert.AreEqual(a.Endpoints[0], b.Machine.Selected.Value.Remote);
        Assert.IsTrue(board.SendData(a));
        Assert.IsTrue(board.SendData(b));
    }

    [TestMethod]
    public void Start_AsksOnlyTheStunServersEachAddressReaches()
    {
        IceStateMachine machine = new(
            IceCredentials.Generate(),
            IceRole.Controlling,
            _timings,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance
        );
        machine.AddLocalEndpoint(0, new IPEndPoint(IPAddress.Parse("2001:db8::1"), 5000));
        machine.AddLocalEndpoint(1, new IPEndPoint(IPAddress.Parse("192.0.2.1"), 5000));
        machine.AddLocalEndpoint(2, new IPEndPoint(IPAddress.Loopback, 5000));
        machine.AddStunServer(new IPEndPoint(IPAddress.IPv6Loopback, 3478));
        machine.AddStunServer(new IPEndPoint(IPAddress.Loopback, 3478));
        machine.AddStunServer(new IPEndPoint(IPAddress.Parse("2001:db8::99"), 3478));

        machine.Start(TimeSpan.Zero);

        List<(int, IPEndPoint)> sent = [];
        while (machine.TryPollTransmit(out IceTransmit transmit))
        {
            sent.Add((transmit.Local, transmit.Destination));
        }

        Assert.AreSequenceEqual(
            new List<(int, IPEndPoint)>
            {
                (0, new IPEndPoint(IPAddress.Parse("2001:db8::99"), 3478)),
                (2, new IPEndPoint(IPAddress.Loopback, 3478)),
            },
            sent,
            Microsoft.VisualStudio.TestTools.UnitTesting.SequenceOrder.InAnyOrder
        );
    }

    [TestMethod]
    public void Controlled_NominationBeforeOwnCheckSucceeds_SelectsPairOnceItDoes()
    {
        IceSwitchboard board = new();
        var controlling = IPAddress.Parse("10.0.0.1");

        // Hold the controlling machine's binding success responses: its own checks succeed and it
        // nominates while every check of the controlled machine is still unanswered.
        board.Hold((from, data) => from.Address.Equals(controlling) && data is [0x01, 0x01, ..]);
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = board.Pair(
            [controlling],
            [IPAddress.Parse("10.0.0.2")],
            _timings
        );

        Assert.IsTrue(board.RunUntil(() => a.Connected, TimeSpan.FromSeconds(10)));
        Assert.IsFalse(b.Connected);

        board.ReleaseHeld();

        Assert.IsTrue(board.RunUntil(() => b.Connected, TimeSpan.FromSeconds(10)));
    }

    [TestMethod]
    public void HotStandby_SwitchesToWarmPair_WhenSelectedPathIsCut()
    {
        IceSwitchboard board = new();
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = Connect(
            board,
            [IPAddress.Parse("10.0.0.1"), IPAddress.Parse("10.1.0.1")],
            [IPAddress.Parse("10.0.0.2"), IPAddress.Parse("10.1.0.2")]
        );
        // ! The test fails here when there is none.
        IPAddress original = a.SelectedAddress!;
        int statesBefore = a.States.Count;

        // Cut the selected path. The other interface's pairs stay warm (hot-standby keep-alive), so the
        // machine switches to one of them once consent on the cut path times out.
        board.Cut(original);

        Assert.IsTrue(
            board.RunUntil(
                () => a.SelectedAddress is { } now && !now.Equals(original),
                _timings.ConsentTimeout * 2
            ),
            $"the machine should switch off the cut path {original}; still on {a.SelectedAddress}."
        );
        // Disconnected while the cut path is silent (the W3C state), Connected again on the alternate; never
        // back to checking.
        IceConnectionState[] states = [.. a.States.Skip(statesBefore)];
        Assert.IsTrue(
            states.All(s => s is IceConnectionState.Connected or IceConnectionState.Disconnected)
                && a.Machine.State == IceConnectionState.Connected,
            $"it stays established across the switch: {string.Join(", ", states)}."
        );
        Assert.IsTrue(board.SendData(a), "data flows over the warm alternate after the switch.");
        Assert.IsTrue(board.RunUntil(() => board.SendData(b), _timings.ConsentTimeout * 2));
    }

    [TestMethod]
    public void FlakyLink_StaysConnectedAndDeliversData_UnderProbabilisticLoss()
    {
        IceSwitchboard board = new();
        (IceSwitchboard.Peer a, _) = Connect(
            board,
            [IPAddress.Parse("10.0.0.1")],
            [IPAddress.Parse("10.0.0.2")]
        );

        // Degrade the only path to 30% loss without cutting it. There is no alternate to switch to, so
        // the machine rides out the loss for two consent timeouts.
        board.SetLossRate(0.30);
        var step = TimeSpan.FromMilliseconds(50);
        int sent = 0;
        int delivered = 0;
        for (
            TimeSpan elapsed = TimeSpan.Zero;
            elapsed < _timings.ConsentTimeout * 2;
            elapsed += step
        )
        {
            sent++;
            delivered += board.SendData(a) ? 1 : 0;
            board.Run(step);
        }

        // Consent checks go once each, 4 to 6 s apart (RFC 7675 section 5.1), so about half of them fail on
        // this link; one answered within every 30 s keeps consent, which the seeded switchboard gives, and a
        // clear majority of datagrams still arrives.
        Assert.AreEqual(IceConnectionState.Connected, a.Machine.State);
        Assert.IsGreaterThan(
            sent * 0.6,
            delivered,
            string.Create(
                CultureInfo.InvariantCulture,
                $"most datagrams cross a 30% loss link; got {delivered}/{sent}."
            )
        );
    }

    // RFC 7675 section 5.1: credentials whose consent lapsed are not used on the pair again, so the path
    // coming back is not enough; a restart with fresh credentials reconnects.
    [TestMethod]
    public void ConsentLost_WithNoAlternate_TakesARestartToRecover()
    {
        IceSwitchboard board = new();
        var address = IPAddress.Parse("10.0.0.1");
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = Connect(
            board,
            [address],
            [IPAddress.Parse("10.0.0.2")]
        );

        board.Cut(address);
        Assert.IsTrue(
            board.RunUntil(() => a.Machine.Selected is null, _timings.ConsentTimeout * 2),
            "consent lapses on a dead path."
        );

        board.Uncut(address);
        Assert.IsFalse(
            board.RunUntil(() => a.Connected, TimeSpan.FromSeconds(10)),
            "the spent credentials are not used on the pair again."
        );

        var fresh = IceCredentials.Generate();
        board.Restart(a, fresh, [address]);
        b.Machine.SetRemoteCredentials(fresh);
        Assert.IsTrue(
            board.RunUntil(() => a.Connected, TimeSpan.FromSeconds(10)),
            "a restart reconnects."
        );
        Assert.IsTrue(board.SendData(a));
    }

    // A modem that dials in again: its address goes, and it has another one some seconds later. Signaling went with the
    // address, so only the checks tell the peer. Consent was to the old 5-tuple (RFC 7675 section 5.1).
    [TestMethod]
    public void TheOnlyAddressGoes_TheNextOneCarriesOn_UnderTheSameCredentials()
    {
        IceSwitchboard board = new();
        var address = IPAddress.Parse("10.0.0.1");
        var next = IPAddress.Parse("10.0.0.3");
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = Connect(
            board,
            [address],
            [IPAddress.Parse("10.0.0.2")]
        );
        _ = board.Stream(TimeSpan.FromSeconds(1));
        board.Trickle = false;

        board.RemoveInterface(a, address);
        board.Run(TimeSpan.FromSeconds(20));
        Assert.AreEqual(
            IceConnectionState.Disconnected,
            a.Machine.State,
            "no restart is asked for."
        );

        TimeSpan back = board.Now;
        board.AddInterface(a, next);
        Assert.IsTrue(
            board.RunUntil(() => a.Connected && IsOnPeerOf(b, next), TimeSpan.FromSeconds(1)),
            $"{a.Machine.State} after {board.Now - back}."
        );
        Assert.IsTrue(board.SendData(a) && board.SendData(b));
    }

    // Without an address a restart could not be offered; it is asked for with the first one, once the time consent lasts
    // is over.
    [TestMethod]
    public void AddressBackAfterConsentLapsed_AsksForTheRestartThen()
    {
        IceSwitchboard board = new();
        var address = IPAddress.Parse("10.0.0.1");
        (IceSwitchboard.Peer a, _) = Connect(board, [address], [IPAddress.Parse("10.0.0.2")]);

        board.RemoveInterface(a, address);
        board.Run(_timings.ConsentTimeout + TimeSpan.FromSeconds(1));
        Assert.AreEqual(IceConnectionState.Disconnected, a.Machine.State);

        var next = IPAddress.Parse("10.0.0.3");
        board.Cut(next);
        board.AddInterface(a, next);
        board.Run(TimeSpan.FromSeconds(1));
        Assert.AreEqual(IceConnectionState.Checking, a.Machine.State);
    }

    [TestMethod]
    public void NoAddressComesBack_Fails()
    {
        IceSwitchboard board = new();
        var address = IPAddress.Parse("10.0.0.1");
        (IceSwitchboard.Peer a, _) = Connect(board, [address], [IPAddress.Parse("10.0.0.2")]);

        board.RemoveInterface(a, address);
        board.Run(_timings.FailureTimeout + TimeSpan.FromSeconds(1));
        Assert.AreEqual(IceConnectionState.Failed, a.Machine.State);
    }

    [TestMethod]
    public void Restart_UnderNewCredentials_Reconnects()
    {
        IceSwitchboard board = new();
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = Connect(
            board,
            [IPAddress.Parse("10.0.0.1")],
            [IPAddress.Parse("10.0.0.2")]
        );

        var fresh = IceCredentials.Generate();
        board.Restart(a, fresh, [IPAddress.Parse("10.0.0.1")]);
        b.Machine.SetRemoteCredentials(fresh);

        Assert.IsTrue(board.RunUntil(() => a.Connected && b.Connected, TimeSpan.FromSeconds(10)));
        Assert.AreEqual(fresh, a.Machine.LocalCredentials);
        Assert.IsTrue(board.SendData(a));
    }

    [TestMethod]
    public void Timeouts_AreNotDueEarly_AndStepOncePerCall()
    {
        IceSwitchboard board = new();
        (IceSwitchboard.Peer a, _) = board.Pair(
            [IPAddress.Parse("10.0.0.1")],
            [IPAddress.Parse("10.0.0.2")],
            _timings
        );
        // ! The test fails here when there is none.
        TimeSpan due = a.Machine.NextTimeout!.Value;

        a.Machine.HandleTimeout(due - TimeSpan.FromTicks(1));
        Assert.AreEqual(due, a.Machine.NextTimeout, "an early call changes nothing.");

        // A driver that fell a long way behind gets one step, then paces at Ta again.
        TimeSpan late = due + TimeSpan.FromSeconds(3);
        a.Machine.HandleTimeout(late);
        Assert.AreEqual(late + _timings.Ta, a.Machine.NextTimeout);
    }

    [TestMethod]
    public void NetworkEvent_KeepsMediaOnTheSelectedPair_WhileEveryPairIsRechecked()
    {
        IceSwitchboard board = new();
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = Connect(
            board,
            [IPAddress.Parse("10.0.0.1"), IPAddress.Parse("10.1.0.1")],
            [IPAddress.Parse("10.0.0.2"), IPAddress.Parse("10.1.0.2")]
        );
        (
            int Local,
            IPEndPoint Remote,
            IceCandidateKind LocalKind,
            IceCandidateKind RemoteKind
        )? selected = a.Machine.Selected;
        int statesBefore = a.States.Count;

        // An address change that left the path working, such as an IPv6 privacy address rotating.
        a.Machine.TriggerRecovery();
        (int sent, int fromA, int fromB) = board.Stream(TimeSpan.FromSeconds(3));

        Assert.AreEqual(sent, fromA, "every datagram is sent and arrives across the re-check.");
        Assert.AreEqual(sent, fromB);
        Assert.AreEqual(selected, a.Machine.Selected);
        Assert.HasCount(statesBefore, a.States, "the state never leaves Connected.");
        Assert.IsTrue(b.Connected);
    }

    [TestMethod]
    public void SilentPathDeath_FailsOverWithinSeconds_AndTheControlledSideFollows()
    {
        IceSwitchboard board = new();
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = Connect(
            board,
            [IPAddress.Parse("10.0.0.1"), IPAddress.Parse("10.1.0.1")],
            [IPAddress.Parse("10.0.0.2"), IPAddress.Parse("10.1.0.2")]
        );
        _ = board.Stream(TimeSpan.FromSeconds(1));
        // ! The test fails here when there is none.
        IPAddress dead = a.SelectedAddress!;
        int statesBefore = a.States.Count;

        // The path dies with no interface event, as in a cellular dead zone: only the silence shows it.
        board.Cut(dead);
        TimeSpan cutAt = board.Now;
        // ! The test fails here when there is none.
        while (
            (a.SelectedAddress!.Equals(dead) || IsOnPeerOf(b, dead))
            && board.Now - cutAt < _timings.ConsentTimeout
        )
        {
            _ = board.Stream(TimeSpan.FromMilliseconds(100));
        }

        // The receiving timeout and no more: the path was checked, and the others were, before it ended.
        TimeSpan failover = board.Now - cutAt;
        Assert.IsInRange(
            _timings.ReceivingTimeout - TimeSpan.FromMilliseconds(300),
            _timings.ReceivingTimeout + TimeSpan.FromMilliseconds(500),
            failover,
            $"took {failover}."
        );
        _ = board.Stream(TimeSpan.FromSeconds(3));
        Assert.AreNotEqual(dead, a.SelectedAddress, "media stays off the dead path.");
        Assert.IsLessThanOrEqualTo(
            2,
            a.States.Count - statesBefore,
            $"one interruption: {string.Join(", ", a.States.Skip(statesBefore))}."
        );
        (int sent, int fromA, int fromB) = board.Stream(TimeSpan.FromSeconds(1));
        Assert.AreEqual(sent, fromA, "media flows over the new path.");
        Assert.AreEqual(sent, fromB);
        Assert.IsTrue(a.Connected && b.Connected);
    }

    [TestMethod]
    public void PeerMoves_MediaFollowsAsSoonAsTheNewAddressAnswers()
    {
        IceSwitchboard board = new();
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = Connect(
            board,
            [IPAddress.Parse("10.0.0.1")],
            [IPAddress.Parse("10.0.0.2")]
        );
        _ = board.Stream(TimeSpan.FromSeconds(1));

        // The peer changes networks. This side learns it only from the address the peer names next.
        board.RemoveInterface(b, IPAddress.Parse("10.0.0.2"));
        _ = board.Stream(TimeSpan.FromMilliseconds(300));
        var next = IPAddress.Parse("10.0.0.3");
        board.AddInterface(b, next);
        TimeSpan named = board.Now;
        while (
            a.Machine.Selected?.Remote.Address.Equals(next) != true
            && board.Now - named < TimeSpan.FromSeconds(10)
        )
        {
            _ = board.Stream(TimeSpan.FromMilliseconds(20));
        }

        TimeSpan took = board.Now - named;
        Assert.IsLessThan(TimeSpan.FromMilliseconds(500), took, $"took {took}.");
    }

    [TestMethod]
    public void PeerSendsOverAnotherPath_MediaFollows()
    {
        IceSwitchboard board = new();
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = Connect(
            board,
            [IPAddress.Parse("10.0.0.1")],
            [IPAddress.Parse("10.0.0.2"), IPAddress.Parse("10.1.0.2")]
        );
        _ = board.Stream(TimeSpan.FromSeconds(1));
        // ! The test fails here when there is none.
        IPAddress lost = b.SelectedAddress!;

        // The peer's cable is pulled: it knows and goes on over its other connection, with addresses named long ago.
        board.RemoveInterface(b, lost);
        TimeSpan at = board.Now;
        while (
            a.Machine.Selected?.Remote.Address.Equals(lost) == true
            && board.Now - at < TimeSpan.FromSeconds(10)
        )
        {
            _ = board.Stream(TimeSpan.FromMilliseconds(20));
        }

        TimeSpan took = board.Now - at;
        Assert.IsLessThan(TimeSpan.FromMilliseconds(500), took, $"took {took}.");
        Assert.IsTrue(b.Connected);
    }

    [TestMethod]
    public void PeerNamesAnotherAddress_WhileThePathWorks_ChangesNothing()
    {
        IceSwitchboard board = new();
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = Connect(
            board,
            [IPAddress.Parse("10.0.0.1")],
            [IPAddress.Parse("10.0.0.2")]
        );
        _ = board.Stream(TimeSpan.FromSeconds(1));
        int statesBefore = a.States.Count;

        board.AddInterface(b, IPAddress.Parse("10.0.0.3"));
        (int sent, int fromA, int fromB) = board.Stream(TimeSpan.FromSeconds(3));

        // ! The test fails here when there is none.
        Assert.AreEqual(IPAddress.Parse("10.0.0.2"), a.Machine.Selected!.Value.Remote.Address);
        Assert.HasCount(statesBefore, a.States, "the state never leaves Connected.");
        Assert.AreEqual(sent, fromA);
        Assert.AreEqual(sent, fromB);
    }

    // The modem the user named first carries the media whatever family it has, and gets it back after an outage.
    [TestMethod]
    public void TheInterfaceNamedFirst_CarriesTheMedia_AndTakesItBack()
    {
        var first = IPAddress.Parse("192.0.2.1");
        var second = IPAddress.Parse("2001:db8::1");
        IceSwitchboard board = new() { Preferred = [first, second] };
        (IceSwitchboard.Peer a, _) = Connect(
            board,
            [second, first],
            [IPAddress.Parse("2001:db8::2"), IPAddress.Parse("192.0.2.2")]
        );
        _ = board.Stream(TimeSpan.FromSeconds(3));
        Assert.AreEqual(first, a.SelectedAddress);

        board.Cut(first);
        _ = board.Stream(TimeSpan.FromSeconds(8));
        Assert.AreEqual(second, a.SelectedAddress, "the spare takes over");

        board.Uncut(first);
        _ = board.Stream(_timings.StandbyPingInterval + TimeSpan.FromSeconds(5));
        Assert.AreEqual(first, a.SelectedAddress);
    }

    [TestMethod]
    public void PreferredPathReturning_TakesTheMediaBack()
    {
        IceSwitchboard board = new();
        var v6 = IPAddress.Parse("2001:db8::1");
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = Connect(
            board,
            [v6, IPAddress.Parse("192.0.2.1")],
            [IPAddress.Parse("2001:db8::2"), IPAddress.Parse("192.0.2.2")]
        );
        Assert.AreEqual(v6, a.SelectedAddress, "IPv6 ranks first.");

        board.Cut(v6);
        _ = board.Stream(TimeSpan.FromSeconds(8));
        // ! The test fails here when there is none.
        Assert.AreEqual(AddressFamily.InterNetwork, a.SelectedAddress!.AddressFamily);

        board.Uncut(v6);
        _ = board.Stream(_timings.StandbyPingInterval + TimeSpan.FromSeconds(5));
        Assert.AreEqual(v6, a.SelectedAddress, "media returns to the higher-priority path.");
        // ! The test fails here when there is none.
        Assert.AreEqual(AddressFamily.InterNetworkV6, b.SelectedAddress!.AddressFamily);
        (int sent, int fromA, int fromB) = board.Stream(TimeSpan.FromSeconds(1));
        Assert.AreEqual(sent, fromA);
        Assert.AreEqual(sent, fromB);
    }

    [TestMethod]
    public void SelectedPathTurnsFarSlower_MediaMovesAndStaysAway()
    {
        IceSwitchboard board = new();
        var first = IPAddress.Parse("2001:db8::1");
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = Connect(
            board,
            [first, IPAddress.Parse("192.0.2.1")],
            [IPAddress.Parse("2001:db8::2"), IPAddress.Parse("192.0.2.2")]
        );
        board.Delay(IPAddress.Parse("192.0.2.1"), TimeSpan.FromMilliseconds(40));
        _ = board.Stream(TimeSpan.FromSeconds(12));
        Assert.AreEqual(first, a.SelectedAddress, "a little slower is no reason.");
        Assert.IsNotNull(a.Machine.Standby(board.Now), "and repairs can go over it.");

        board.Delay(first, TimeSpan.FromMilliseconds(300));
        _ = board.Stream(TimeSpan.FromSeconds(12));
        Assert.AreNotEqual(first, a.SelectedAddress, "media leaves the slow path.");
        Assert.AreEqual(b.SelectedAddress, IPAddress.Parse("192.0.2.2"), "the peer follows.");

        _ = board.Stream(TimeSpan.FromSeconds(90));
        Assert.AreNotEqual(first, a.SelectedAddress, "and stays away while it is slow.");
        Assert.IsNull(a.Machine.Standby(board.Now), "repairs would come too late over it.");

        board.Delay(first, TimeSpan.Zero);
        _ = board.Stream(TimeSpan.FromSeconds(12));
        Assert.AreEqual(first, a.SelectedAddress, "it returns once the path is quick again.");
    }

    // A modem that went silent and answers again, but only just: media stays where it went.
    [TestMethod]
    public void SilentPathReturnsFarSlower_MediaStaysAway()
    {
        IceSwitchboard board = new();
        var first = IPAddress.Parse("2001:db8::1");
        (IceSwitchboard.Peer a, _) = Connect(
            board,
            [first, IPAddress.Parse("192.0.2.1")],
            [IPAddress.Parse("2001:db8::2"), IPAddress.Parse("192.0.2.2")]
        );
        board.Cut(first);
        _ = board.Stream(TimeSpan.FromSeconds(5));
        Assert.AreNotEqual(first, a.SelectedAddress);

        board.Delay(first, TimeSpan.FromMilliseconds(300));
        board.Uncut(first);
        for (int second = 0; second < 20; second++)
        {
            _ = board.Stream(TimeSpan.FromSeconds(1));
            Assert.AreNotEqual(first, a.SelectedAddress);
        }
    }

    [TestMethod]
    public void EveryPathIsSlow_MediaStays()
    {
        IceSwitchboard board = new();
        var first = IPAddress.Parse("2001:db8::1");
        var second = IPAddress.Parse("192.0.2.1");
        (IceSwitchboard.Peer a, _) = Connect(
            board,
            [first, second],
            [IPAddress.Parse("2001:db8::2"), IPAddress.Parse("192.0.2.2")]
        );
        int statesBefore = a.States.Count;

        board.Delay(first, TimeSpan.FromMilliseconds(300));
        board.Delay(second, TimeSpan.FromMilliseconds(250));
        _ = board.Stream(TimeSpan.FromSeconds(40));

        Assert.AreEqual(first, a.SelectedAddress);
        Assert.HasCount(statesBefore, a.States);
    }

    [TestMethod]
    public void OneWayMedia_StaysOnTheSelectedPair()
    {
        IceSwitchboard board = new();
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = Connect(
            board,
            [IPAddress.Parse("10.0.0.1"), IPAddress.Parse("10.1.0.1")],
            [IPAddress.Parse("10.0.0.2"), IPAddress.Parse("10.1.0.2")]
        );
        (
            int Local,
            IPEndPoint Remote,
            IceCandidateKind LocalKind,
            IceCandidateKind RemoteKind
        )? selectedA = a.Machine.Selected;
        (
            int Local,
            IPEndPoint Remote,
            IceCandidateKind LocalKind,
            IceCandidateKind RemoteKind
        )? selectedB = b.Machine.Selected;

        // A publisher with no media coming back: the selected pair sees only its keep-alives.
        var step = TimeSpan.FromMilliseconds(20);
        for (TimeSpan elapsed = TimeSpan.Zero; elapsed < TimeSpan.FromMinutes(2); elapsed += step)
        {
            Assert.IsTrue(board.SendData(a));
            board.Run(step);
        }

        Assert.AreEqual(selectedA, a.Machine.Selected);
        Assert.AreEqual(selectedB, b.Machine.Selected);
    }

    [TestMethod]
    [DataRow(true, DisplayName = "trickled")]
    [DataRow(false, DisplayName = "peer-reflexive, no signaling")]
    public void InterfaceComingUp_IsCheckedMidSession_AndTakesOverWhenTheOldOneGoes(bool trickle)
    {
        IceSwitchboard board = new();
        var wifi = IPAddress.Parse("10.0.0.1");
        var cellular = IPAddress.Parse("10.1.0.1");
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = Connect(
            board,
            [wifi],
            [IPAddress.Parse("10.0.0.2"), IPAddress.Parse("10.1.0.2")]
        );
        board.Trickle = trickle;

        // The modem attaches: no restart, its pairs are checked alongside the live one.
        board.AddInterface(a, cellular);
        _ = board.Stream(TimeSpan.FromSeconds(2));
        Assert.AreEqual(
            wifi,
            a.SelectedAddress,
            "media stays where it is while the new pairs check."
        );

        // Wi-Fi drops with an interface event: the warm cellular pair takes over at once.
        board.RemoveInterface(a, wifi);
        TimeSpan removedAt = board.Now;
        Assert.AreEqual(cellular, a.SelectedAddress);
        while (IsOnPeerOf(b, wifi) && board.Now - removedAt < TimeSpan.FromSeconds(5))
        {
            _ = board.Stream(TimeSpan.FromMilliseconds(20));
        }

        Assert.IsLessThan(
            TimeSpan.FromSeconds(1),
            board.Now - removedAt,
            "the controlled side follows within the time the media takes to arrive."
        );
        (int sent, int fromA, int fromB) = board.Stream(TimeSpan.FromSeconds(1));
        Assert.AreEqual(sent, fromA);
        Assert.AreEqual(sent, fromB);
        Assert.IsTrue(a.Connected && b.Connected);
    }

    [TestMethod]
    public void Connected_ChecksAtTheKeepAliveCadence_NotThePacingRate()
    {
        IceSwitchboard board = new();
        _ = Connect(board, [IPAddress.Parse("10.0.0.1")], [IPAddress.Parse("10.0.0.2")]);
        int before = board.ChecksDelivered;

        _ = board.Stream(TimeSpan.FromMinutes(1));

        // Each side pings the selected pair every 2.5 s once its round trip is stable: about 48 checks a
        // minute. A check answering every request would bounce at the 50 ms pacing rate, about 2400.
        int checks = board.ChecksDelivered - before;
        Assert.IsLessThan(
            80,
            checks,
            string.Create(CultureInfo.InvariantCulture, $"{checks} checks in a quiet minute.")
        );
    }

    [TestMethod]
    public void RepairsOnTheStandbyPath_LeaveBothSelectionsWhereTheyAre()
    {
        IceSwitchboard board = new();
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = Connect(
            board,
            [IPAddress.Parse("10.0.0.1"), IPAddress.Parse("10.1.0.1")],
            [IPAddress.Parse("10.0.0.2"), IPAddress.Parse("10.1.0.2")]
        );
        _ = board.Stream(TimeSpan.FromSeconds(3));
        (
            int Local,
            IPEndPoint Remote,
            IceCandidateKind LocalKind,
            IceCandidateKind RemoteKind
        )? selectedA = a.Machine.Selected;
        (
            int Local,
            IPEndPoint Remote,
            IceCandidateKind LocalKind,
            IceCandidateKind RemoteKind
        )? selectedB = b.Machine.Selected;
        Assert.IsNotNull(a.Machine.Standby(board.Now), "the other interface stands by.");
        // ! The test fails here when there is none.
        Assert.AreNotEqual(selectedA!.Value.Local, a.Machine.Standby(board.Now)!.Value.Local);

        // Media on the selected pair, a repair on the standby for every few media packets.
        var step = TimeSpan.FromMilliseconds(20);
        int repairs = 0;
        for (TimeSpan elapsed = TimeSpan.Zero; elapsed < TimeSpan.FromSeconds(20); elapsed += step)
        {
            Assert.IsTrue(board.SendData(a));
            Assert.IsTrue(board.SendData(b));
            repairs += board.SendOnStandby(a) ? 1 : 0;
            board.Run(step);
        }

        Assert.IsGreaterThan(500, repairs);
        Assert.AreEqual(selectedA, a.Machine.Selected);
        Assert.AreEqual(selectedB, b.Machine.Selected, "the controlled side follows nominations.");
    }

    private static bool IsOnPeerOf(IceSwitchboard.Peer peer, IPAddress address) =>
        peer.Machine.Selected?.Remote.Address.Equals(address) == true;

    // Connects a pair and lets hot-standby keep-alives validate the alternates.
    private static (IceSwitchboard.Peer A, IceSwitchboard.Peer B) Connect(
        IceSwitchboard board,
        IPAddress[] controlling,
        IPAddress[] controlled
    )
    {
        (IceSwitchboard.Peer a, IceSwitchboard.Peer b) = board.Pair(
            controlling,
            controlled,
            _timings
        );
        Assert.IsTrue(
            board.RunUntil(() => a.Connected && b.Connected, TimeSpan.FromSeconds(10)),
            "the machines connect within ten seconds"
        );
        board.Run(_timings.StandbyPingInterval * 2);
        return (a, b);
    }
}
