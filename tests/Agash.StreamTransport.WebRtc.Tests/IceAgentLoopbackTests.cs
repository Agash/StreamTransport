using Agash.StreamTransport.WebRtc.Ice;

namespace Agash.StreamTransport.WebRtc.Tests;

/// <summary>
/// Drives two real <see cref="IceAgent"/> instances over loopback UDP, wiring each agent's gathered
/// candidates into the other (simulating trickle signaling), and asserts the full ICE handshake completes
/// and a media datagram flows across the selected pair.
/// </summary>
[TestClass]
// Real-socket loopback E2E (two IceAgents over UDP): reliable on Windows, Linux and real macOS hardware, but the
// handshake races on the GitHub macOS runner's loopback. Off the gate; runs in the non-gating Integration leg. (#1)
[TestCategory("Integration")]
public sealed class IceAgentLoopbackTests
{
    public TestContext TestContext { get; set; }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task TwoAgents_OverLoopback_ConnectAndCarryData()
    {
        var offererCreds = IceCredentials.Generate();
        var answererCreds = IceCredentials.Generate();

        await using var offerer = new IceAgent(
            offererCreds,
            IceRole.Controlling,
            includeLoopback: true
        );
        await using var answerer = new IceAgent(
            answererCreds,
            IceRole.Controlled,
            includeLoopback: true
        );

        offerer.SetRemoteCredentials(answererCreds);
        answerer.SetRemoteCredentials(offererCreds);

        // Trickle: each agent's local candidates become the other's remote candidates.
        offerer.LocalCandidateGathered += (_, item) => answerer.AddRemoteCandidate(item);
        answerer.LocalCandidateGathered += (_, item) => offerer.AddRemoteCandidate(item);

        var offererConnected = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var answererConnected = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        offerer.StateChanged += (_, s) =>
        {
            if (s == IceConnectionState.Connected)
            {
                offererConnected.TrySetResult();
            }
        };
        answerer.StateChanged += (_, s) =>
        {
            if (s == IceConnectionState.Connected)
            {
                answererConnected.TrySetResult();
            }
        };

        var received = new TaskCompletionSource<byte[]>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        answerer.DataReceived += (_, datagram) => received.TrySetResult(datagram.Data.ToArray());

        offerer.Start();
        answerer.Start();

        await Task.WhenAll(offererConnected.Task, answererConnected.Task)
            .WaitAsync(
                TimeSpan.FromSeconds(15),
                TimeProvider.System,
                TestContext.CancellationToken
            );

        Assert.AreEqual(IceConnectionState.Connected, offerer.State);
        Assert.AreEqual(IceConnectionState.Connected, answerer.State);

        // Send a non-STUN datagram (stand-in for DTLS/SRTP) over the selected pair; it must arrive.
        byte[] payload = [0x16, 0xfe, 0xfd, 0x01, 0x02, 0x03]; // looks like a DTLS record (first byte 0x16).
        await offerer.SendAsync(payload, cancellationToken: TestContext.CancellationToken);

        byte[] got = await received.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TimeProvider.System,
            TestContext.CancellationToken
        );
        Assert.AreSequenceEqual(payload, got);
    }
}
