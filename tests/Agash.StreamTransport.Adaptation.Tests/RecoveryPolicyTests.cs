using System.Globalization;

namespace Agash.StreamTransport.Adaptation.Tests;

// The hybrid retransmission/FEC plan: libwebrtc's mode switches, and a group sized from the loss.
[TestClass]
public sealed class RecoveryPolicyTests
{
    private static readonly RecoveryPolicy _policy = new();

    // A repair that cannot make the receiver's playout budget is not asked for; FEC carries the loss even
    // on a round trip that would otherwise retransmit only.
    [TestMethod]
    public void RoundTripBeyondThePlayoutBudget_RepairsWithFecOnly()
    {
        RecoveryPlan plan = _policy.Plan(
            Inputs(0.05, 10) with
            {
                RoundTrip = TimeSpan.FromMilliseconds(120),
                PlayoutBudget = TimeSpan.FromMilliseconds(100),
            }
        );

        Assert.IsFalse(plan.Retransmit);
        Assert.IsTrue(plan.Fec);
    }

    [TestMethod]
    public void RoundTripWithinThePlayoutBudget_Retransmits() =>
        Assert.IsTrue(
            _policy
                .Plan(Inputs(0.05, 10) with { PlayoutBudget = TimeSpan.FromMilliseconds(100) })
                .Retransmit
        );

    [TestMethod]
    public void NoLoss_SendsNoFec() => Assert.IsFalse(_policy.Plan(Inputs(0, 80)).Fec);

    [TestMethod]
    public void ShortRoundTrip_RetransmitsOnly()
    {
        RecoveryPlan plan = _policy.Plan(Inputs(0.05, 10));

        Assert.IsFalse(plan.Fec);
        Assert.IsTrue(plan.Retransmit);
    }

    [TestMethod]
    public void SmallFrames_OnAModerateRoundTrip_SendNoFec()
    {
        // 150 kbit/s at 30 fps is 625 bytes a frame.
        Assert.IsFalse(_policy.Plan(Inputs(0.05, 60, bps: 150_000)).Fec);
        Assert.IsTrue(_policy.Plan(Inputs(0.05, 250, bps: 150_000)).Fec);
    }

    [TestMethod]
    public void GroupShrinks_AsLossGrows_AndKeepsTheTarget()
    {
        int previous = int.MaxValue;
        foreach (double loss in new[] { 0.002, 0.01, 0.03, 0.08 })
        {
            RecoveryPlan plan = _policy.Plan(Inputs(loss, 80));
            Assert.IsTrue(plan.Fec);
            Assert.IsTrue(plan.Retransmit, "retransmission repairs what FEC leaves.");
            Assert.IsLessThanOrEqualTo(previous, plan.FecGroupSize);
            if (plan.FecGroupSize > 2)
            {
                Assert.IsLessThanOrEqualTo(
                    0.01,
                    RecoveryPolicy.Unrecoverable(loss, plan.FecGroupSize + 1),
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"loss {loss}: group {plan.FecGroupSize}"
                    )
                );
            }

            previous = plan.FecGroupSize;
        }

        Assert.AreEqual(
            60,
            _policy.Plan(Inputs(0.002, 80)).FecGroupSize,
            "low loss: the group reaches the span limit, five frames of twelve packets, so one repair goes per 60."
        );
        Assert.AreEqual(2, _policy.Plan(Inputs(0.08, 80)).FecGroupSize, "dense as it gets: 50%.");
    }

    [TestMethod]
    public void Group_SpansAtMostTwoRoundTripsOfFrames()
    {
        // 30 fps and a 20 ms round trip: about one frame, two packets a frame here.
        RecoveryPlan plan = _policy.Plan(
            new RecoveryInputs(0.001, TimeSpan.FromMilliseconds(20), 4_000_000, 30, 2)
        );

        Assert.AreEqual(2, plan.FecGroupSize);
    }

    // RFC 8627 section 1.1.8: no repair for packets longer ago than the window. A group that takes longer to fill would
    // never be finished.
    [TestMethod]
    [DataRow(1000, 60)]
    [DataRow(100, 30)]
    [DataRow(10, 10)]
    public void Group_FitsTheRepairWindow(int window, int group)
    {
        // 30 frames of 10 packets a second, on a path long enough for the most frames a repair may span.
        RecoveryInputs inputs = new(
            0.001,
            TimeSpan.FromMilliseconds(300),
            4_000_000,
            30,
            10,
            RepairWindow: TimeSpan.FromMilliseconds(window)
        );

        Assert.AreEqual(group, _policy.Plan(inputs).FecGroupSize);
    }

    [TestMethod]
    public void Unrecoverable_IsTheBinomialTail()
    {
        Assert.AreEqual(0, RecoveryPolicy.Unrecoverable(0, 10), 1e-12);
        Assert.AreEqual(
            1 - (0.9 * 0.9) - (2 * 0.1 * 0.9),
            RecoveryPolicy.Unrecoverable(0.1, 2),
            1e-12
        );
    }

    private static RecoveryInputs Inputs(double loss, int rttMs, long bps = 4_000_000) =>
        new(loss, TimeSpan.FromMilliseconds(rttMs), bps, 30, 12);
}
