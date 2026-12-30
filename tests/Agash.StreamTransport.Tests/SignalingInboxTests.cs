namespace Agash.StreamTransport.Tests;

/// <summary>What a signaling channel's receiver is promised: everything, in order, one at a time.</summary>
[TestClass]
public sealed class SignalingInboxTests(TestContext context)
{
    private static readonly SessionDescription _offer = new(SdpKind.Offer, "offer");
    private static readonly IceCandidateInit _candidate = new("candidate", "0", 0);

    [TestMethod]
    public async Task Connect_AfterMessagesArrived_HandsThemOverInOrder()
    {
        SignalingInbox inbox = new();
        await inbox.DeliverAsync(_offer, context.CancellationToken);
        await inbox.DeliverAsync(_candidate, context.CancellationToken);
        RecordingSignalingReceiver receiver = new();

        using IDisposable connection = await inbox.ConnectAsync(
            receiver,
            context.CancellationToken
        );

        CollectionAssert.AreEqual(new object[] { _offer, _candidate }, receiver.Received);
    }

    // Trickled candidates that overtake their offer are still that offer's.
    [TestMethod]
    public async Task Connect_AfterCandidatesCameBeforeTheOffer_HandsThemOver()
    {
        SignalingInbox inbox = new();
        await inbox.DeliverAsync(_candidate, context.CancellationToken);
        await inbox.DeliverAsync(_offer, context.CancellationToken);
        RecordingSignalingReceiver receiver = new();

        using IDisposable connection = await inbox.ConnectAsync(
            receiver,
            context.CancellationToken
        );

        CollectionAssert.AreEqual(new object[] { _candidate, _offer }, receiver.Received);
    }

    [TestMethod]
    public async Task Connect_AfterASecondOffer_DropsTheFirstNegotiation()
    {
        SignalingInbox inbox = new();
        SessionDescription second = new(SdpKind.Offer, "second");
        await inbox.DeliverAsync(_offer, context.CancellationToken);
        await inbox.DeliverAsync(_candidate, context.CancellationToken);
        await inbox.DeliverAsync(second, context.CancellationToken);
        RecordingSignalingReceiver receiver = new();

        using IDisposable connection = await inbox.ConnectAsync(
            receiver,
            context.CancellationToken
        );

        CollectionAssert.AreEqual(new object[] { second }, receiver.Received);
    }

    [TestMethod]
    public async Task Connect_WithAReceiverConnected_Throws()
    {
        SignalingInbox inbox = new();
        IDisposable first = await inbox.ConnectAsync(
            new RecordingSignalingReceiver(),
            context.CancellationToken
        );

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await inbox.ConnectAsync(new RecordingSignalingReceiver(), context.CancellationToken)
        );

        first.Dispose();
        using IDisposable next = await inbox.ConnectAsync(
            new RecordingSignalingReceiver(),
            context.CancellationToken
        );
    }

    [TestMethod]
    public async Task Deliver_WhenTheReceiverFails_ReachesTheSenderAndNotTheNextOne()
    {
        SignalingInbox inbox = new();
        FailingOnceReceiver receiver = new();
        using IDisposable connection = await inbox.ConnectAsync(
            receiver,
            context.CancellationToken
        );

        await Assert.ThrowsExactlyAsync<FormatException>(async () =>
            await inbox.DeliverAsync(_offer, context.CancellationToken)
        );
        await inbox.DeliverAsync(_candidate, context.CancellationToken);

        Assert.AreEqual(1, receiver.Candidates);
    }

    [TestMethod]
    public async Task Deliver_WhileTheReceiverIsBusy_Waits()
    {
        SignalingInbox inbox = new();
        HeldReceiver receiver = new();
        using IDisposable connection = await inbox.ConnectAsync(
            receiver,
            context.CancellationToken
        );

        Task offer = inbox.DeliverAsync(_offer, context.CancellationToken).AsTask();
        await receiver.Entered.Task.WaitAsync(context.CancellationToken);
        Task candidate = inbox.DeliverAsync(_candidate, context.CancellationToken).AsTask();
        Assert.IsFalse(candidate.IsCompleted);
        Assert.AreEqual(0, receiver.Candidates);

        receiver.Release.SetResult();
        await Task.WhenAll(offer, candidate);
        Assert.AreEqual(1, receiver.Candidates);
    }

    private sealed class FailingOnceReceiver : ISignalingReceiver
    {
        public int Candidates { get; private set; }

        public ValueTask OnDescriptionAsync(
            SessionDescription description,
            CancellationToken cancellationToken = default
        ) => throw new FormatException("not an offer");

        public ValueTask OnCandidateAsync(
            IceCandidateInit candidate,
            CancellationToken cancellationToken = default
        )
        {
            Candidates++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class HeldReceiver : ISignalingReceiver
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Candidates { get; private set; }

        public async ValueTask OnDescriptionAsync(
            SessionDescription description,
            CancellationToken cancellationToken = default
        )
        {
            Entered.SetResult();
            await Release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        public ValueTask OnCandidateAsync(
            IceCandidateInit candidate,
            CancellationToken cancellationToken = default
        )
        {
            Candidates++;
            return ValueTask.CompletedTask;
        }
    }
}
