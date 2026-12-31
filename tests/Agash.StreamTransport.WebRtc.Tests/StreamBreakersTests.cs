using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Congestion;
using Agash.StreamTransport.WebRtc.Ice;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Agash.StreamTransport.WebRtc.Tests;

// RFC 8083 on a connection whose media moves: a breaker watches one path (section 4.5's 5-tuple).
[TestClass]
public sealed class StreamBreakersTests
{
    private const uint Ssrc = 0xAAAA_0001;
    private const byte HeavyLoss = 250;
    private static readonly TimeSpan _roundTrip = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan _slow = TimeSpan.FromMilliseconds(1700);
    private static readonly IcePath _first = Path("10.0.0.1");
    private static readonly IcePath _second = Path("10.0.1.1");

    private readonly FakeTimeProvider _time = new();
    private ushort _sequence = 65_400;

    [TestMethod]
    public async Task PathChanged_TheOldPathsLossDoesNotCountOnTheNewOne()
    {
        await using IceSession ice = Session();
        StreamBreakers breakers = Breakers(ice);
        breakers.OnPathChanged(_first);
        Send(breakers, seconds: 18, HeavyLoss, _slow);
        ushort lastOnFirst = _sequence;

        breakers.OnPathChanged(_second);
        List<CircuitBreakerState> states = [];
        breakers.Changed += (_, change) => states.Add(change.State);
        SendPackets(breakers);
        // The first reports still tell of the path media left, one of them of both.
        breakers.OnReport(Ssrc, lastOnFirst - 50u, HeavyLoss, _slow);
        SendPackets(breakers);
        breakers.OnReport(Ssrc, _sequence, HeavyLoss, _slow);
        Send(breakers, seconds: 60, loss: 0, _roundTrip);

        Assert.AreEqual(CircuitBreakerState.Closed, breakers.State);
        Assert.IsEmpty(states);
    }

    [TestMethod]
    public async Task Open_MovingToAnotherPathResumesAtOnce_AndTheOldOneStaysStopped()
    {
        await using IceSession ice = Session();
        StreamBreakers breakers = Breakers(ice);
        breakers.OnPathChanged(_first);
        Send(breakers, seconds: 60, HeavyLoss, _slow);
        Assert.AreEqual(CircuitBreakerState.Open, breakers.State);

        breakers.OnPathChanged(_second);
        Assert.AreEqual(CircuitBreakerState.Closed, breakers.State);

        breakers.OnPathChanged(_first);
        Assert.AreEqual(CircuitBreakerState.Open, breakers.State, "too soon on this path");
        Assert.IsFalse(breakers.TryResume());

        _time.Advance(TimeSpan.FromMinutes(1));
        breakers.OnTick();
        Assert.AreEqual(CircuitBreakerState.Closed, breakers.State);
    }

    [TestMethod]
    public async Task WithoutAPath_NoReportIsMissed()
    {
        await using IceSession ice = Session();
        StreamBreakers breakers = Breakers(ice);
        breakers.OnPathChanged(_first);
        Send(breakers, seconds: 5, loss: 0, _roundTrip);

        breakers.OnPathChanged(path: null);
        for (int i = 0; i < 30; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            breakers.OnTick();
        }

        Assert.AreEqual(CircuitBreakerState.Closed, breakers.State);

        breakers.OnPathChanged(_first);
        breakers.OnTick();
        Assert.AreEqual(
            CircuitBreakerState.Closed,
            breakers.State,
            "the wait is not held against it"
        );
    }

    private static IcePath Path(string local) =>
        new(
            new IPEndPoint(IPAddress.Parse(local), 5000),
            new IPEndPoint(IPAddress.Parse("10.0.0.2"), 5000),
            IceCandidateKind.Host,
            IceCandidateKind.Host
        );

    private IceSession Session() =>
        new(
            new PeerConnectionOptions { Media = [] },
            NullLoggerFactory.Instance,
            _time,
            meterFactory: null
        );

    private StreamBreakers Breakers(IceSession ice) =>
        new(options: null, new ConnectionClock(_time), ice, NullLogger.Instance);

    // A second of video at about five megabits, with a report on it.
    private void Send(StreamBreakers breakers, int seconds, byte loss, TimeSpan roundTrip)
    {
        for (int i = 0; i < seconds && breakers.State != CircuitBreakerState.Open; i++)
        {
            SendPackets(breakers);
            breakers.OnReport(Ssrc, _sequence, loss, roundTrip);
        }
    }

    private void SendPackets(StreamBreakers breakers)
    {
        for (int i = 0; i < 500; i++)
        {
            breakers.OnSent(Ssrc, ++_sequence, 1200);
        }

        _time.Advance(TimeSpan.FromSeconds(1));
    }
}
