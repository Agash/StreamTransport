namespace Agash.StreamTransport.Adaptation.Tests;

// RFC 6679 sections 7.2 and 7.4.
[TestClass]
public sealed class EcnValidatorTests
{
    private static readonly TimeSpan _now = TimeSpan.FromSeconds(1);

    [TestMethod]
    public void MarkFor_Disabled_MarksNothing()
    {
        EcnValidator validator = new();

        Assert.IsTrue(
            Enumerable
                .Range(0, 20)
                .All(i => validator.MarkFor(i, EcnCodepoint.Ect1, _now) == EcnCodepoint.NotEct)
        );
    }

    // Section 7.2.1: a small fraction while testing, never all.
    [TestMethod]
    public void MarkFor_Testing_MarksAFraction()
    {
        EcnValidator validator = new();
        validator.Start();

        int marked = Enumerable
            .Range(0, 40)
            .Count(i => validator.MarkFor(i, EcnCodepoint.Ect1, _now) != EcnCodepoint.NotEct);

        Assert.AreEqual(10, marked);
    }

    // More than three marked packets arriving with their mark make the path capable, and then all is marked.
    [TestMethod]
    public void OnFeedback_MarksArrivingIntact_MakesThePathCapable()
    {
        EcnValidator validator = new();
        validator.Start();
        List<PacketObservation> observations = Send(validator, 40);

        validator.OnFeedback(Arrive(observations, static sent => sent), _now);

        Assert.AreEqual(EcnState.Capable, validator.State);
        Assert.AreEqual(EcnCodepoint.Ect1, validator.MarkFor(100, EcnCodepoint.Ect1, _now));
        Assert.AreEqual(EcnCodepoint.Ect1, validator.MarkFor(101, EcnCodepoint.Ect1, _now));
    }

    [TestMethod]
    public void OnFeedback_CeMarks_CountAsCarried()
    {
        EcnValidator validator = new();
        validator.Start();
        List<PacketObservation> observations = Send(validator, 40);

        validator.OnFeedback(
            Arrive(observations, static sent =>
                sent == EcnCodepoint.NotEct ? sent : EcnCodepoint.Ce
            ),
            _now
        );

        Assert.AreEqual(EcnState.Capable, validator.State);
    }

    // Section 7.4: a middlebox that clears the field (bleaching) or rewrites ECT(1) to ECT(0).
    [TestMethod]
    [DataRow(EcnCodepoint.NotEct, DisplayName = "bleached")]
    [DataRow(EcnCodepoint.Ect0, DisplayName = "rewritten")]
    public void OnFeedback_MarksChangedOnTheWay_FailsThePath(EcnCodepoint arrivesAs)
    {
        EcnValidator validator = new();
        validator.Start();
        List<PacketObservation> observations = Send(validator, 40);

        validator.OnFeedback(
            Arrive(observations, sent => sent == EcnCodepoint.NotEct ? sent : arrivesAs),
            _now
        );

        Assert.AreEqual(EcnState.Failed, validator.State);
        Assert.AreEqual(EcnCodepoint.NotEct, validator.MarkFor(100, EcnCodepoint.Ect1, _now));
    }

    // A path that drops ECT packets while unmarked ones get through.
    [TestMethod]
    public void OnFeedback_MarkedPacketsLostWhileUnmarkedArrive_FailsThePath()
    {
        EcnValidator validator = new();
        validator.Start();
        List<PacketObservation> observations = Send(validator, 40);

        validator.OnFeedback(
            [
                .. observations.Select(static o =>
                    o.Ecn == EcnCodepoint.NotEct
                        ? o with
                        {
                            Outcome = PacketOutcome.Delivered,
                        }
                        : o with
                        {
                            Outcome = PacketOutcome.Lost,
                        }
                ),
            ],
            _now
        );

        Assert.AreEqual(EcnState.Failed, validator.State);
    }

    // A burst that takes marked and unmarked packets alike says nothing about the marks.
    [TestMethod]
    [DataRow(0, DisplayName = "while testing")]
    [DataRow(40, DisplayName = "once capable")]
    public void OnFeedback_BurstOfLosses_KeepsThePath(int before)
    {
        EcnValidator validator = new();
        validator.Start();
        List<PacketObservation> sent = Send(validator, before + 12);
        validator.OnFeedback(Arrive(sent[..before], static mark => mark), _now);

        // Sent while testing, mostly unmarked, and reported after the path became capable.
        validator.OnFeedback(Arrive(sent[before..], static mark => mark), _now);
        validator.OnFeedback([.. Send(validator, 12, 200).Select(Lost)], _now);
        validator.OnFeedback(Arrive(Send(validator, 3, 300), static sent => sent), _now);

        Assert.AreEqual(EcnState.Capable, validator.State);
    }

    // Section 7.4.1: heavy loss on a capable path goes back to the initiation, and a path that only had an outage is
    // capable again.
    [TestMethod]
    public void OnFeedback_OutageOnACapablePath_TestsItAgain()
    {
        EcnValidator validator = new();
        validator.Start();
        validator.OnFeedback(Arrive(Send(validator, 40), static sent => sent), _now);

        validator.OnFeedback([.. Send(validator, 40, 100).Select(Lost)], _now);

        Assert.AreEqual(EcnState.Testing, validator.State);
        validator.OnFeedback(Arrive(Send(validator, 40, 200), static sent => sent), _now);
        Assert.AreEqual(EcnState.Capable, validator.State);
    }

    // Section 7.4.1: after a failure, try again later.
    [TestMethod]
    public void MarkFor_AfterTheRetryInterval_TestsAgain()
    {
        EcnValidator validator = new(TimeSpan.FromSeconds(10));
        validator.Start();
        List<PacketObservation> observations = Send(validator, 40);
        validator.OnFeedback(Arrive(observations, static _ => EcnCodepoint.NotEct), _now);
        Assert.AreEqual(EcnState.Failed, validator.State);

        Assert.AreEqual(
            EcnCodepoint.NotEct,
            validator.MarkFor(200, EcnCodepoint.Ect1, _now + TimeSpan.FromSeconds(5))
        );
        Assert.AreEqual(
            EcnCodepoint.Ect1,
            validator.MarkFor(201, EcnCodepoint.Ect1, _now + TimeSpan.FromSeconds(11))
        );
        Assert.AreEqual(EcnState.Testing, validator.State);
    }

    // Packets sent as marked, as observations carrying the codepoint they were sent with.
    private static List<PacketObservation> Send(EcnValidator validator, int count, int from = 0) =>
        [
            .. Enumerable
                .Range(from, count)
                .Select(i =>
                {
                    EcnCodepoint sent = validator.MarkFor(i, EcnCodepoint.Ect1, _now);
                    return new PacketObservation(
                        new SentPacket(i, 1200, _now, TrafficClass.Video),
                        PacketOutcome.Delivered,
                        _now,
                        sent
                    );
                }),
        ];

    private static PacketObservation Lost(PacketObservation sent) =>
        sent with
        {
            Outcome = PacketOutcome.Lost,
        };

    private static PacketObservation[] Arrive(
        List<PacketObservation> sent,
        Func<EcnCodepoint, EcnCodepoint> path
    ) => [.. sent.Select(o => o with { Ecn = path(o.Ecn) })];
}
