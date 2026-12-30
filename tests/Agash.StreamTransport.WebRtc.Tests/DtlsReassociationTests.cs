using System.Net;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Sdp;
using Dtls.Core;

namespace Agash.StreamTransport.WebRtc.Tests;

// RFC 8842 sections 5 and 6: a new DTLS association comes with an ICE restart, which gives it its own
// 5-tuple. Its handshake runs on the restarted session's pair while the old association carries media,
// and media moves to the new keys once it is up.
[TestClass]
public sealed class DtlsReassociationTests
{
    private static readonly SdpCodec _h264 = new(
        96,
        "H264",
        90000,
        Channels: null,
        "packetization-mode=1",
        ["nack", "nack pli"]
    );

    public TestContext TestContext { get; set; }

    // Section 5.5: the offerer asks with a new tls-id, actpass and an ICE restart, here with a rotated
    // certificate; the answerer agrees with a new tls-id of its own (section 5.2). Both sides end on the
    // new association, authenticated by the new certificate, and media keeps flowing both ways.
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task Renewal_MovesMediaToANewAssociation()
    {
        InMemoryIceNetwork network = new();
        using var first = RtcCertificate.Generate();
        using var rotated = RtcCertificate.Generate();
        using var other = RtcCertificate.Generate();
        await using PeerConnection a = Peer(network, "10.0.0.1", 0xAAAA_0001, first);
        await using PeerConnection b = Peer(network, "10.0.0.2", 0xBBBB_0001, other);
        SdpDescription firstAnswer = await ConnectAsync(a, b);
        TaskCompletionSource<SrtpProtectionProfile> aRenewed = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        TaskCompletionSource<SrtpProtectionProfile> bRenewed = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        a.DtlsAssociationRenewed += (_, profile) => aRenewed.TrySetResult(profile);
        b.DtlsAssociationRenewed += (_, profile) => bRenewed.TrySetResult(profile);

        SdpDescription offer = a.RenewDtlsAssociation(rotated);
        b.SetRemoteDescription(offer, SdpType.Offer);
        SdpDescription answer = b.CreateAnswer();
        a.SetRemoteDescription(answer, SdpType.Answer);

        Assert.AreEqual(rotated.Fingerprint, offer.Media[0].Fingerprints[0]);
        Assert.AreEqual(SdpSetup.ActPass, offer.Media[0].Setup);
        Assert.AreNotEqual(firstAnswer.Media[0].TlsId, answer.Media[0].TlsId);
        await Task.WhenAll(aRenewed.Task, bRenewed.Task)
            .WaitAsync(
                TimeSpan.FromSeconds(30),
                TimeProvider.System,
                TestContext.CancellationToken
            );
        Assert.AreEqual(PeerConnectionState.Connected, a.State);
        Assert.AreEqual(PeerConnectionState.Connected, b.State);

        await FlowsAsync(a, b, 0xAAAA_0001);
        await FlowsAsync(b, a, 0xBBBB_0001);
    }

    // Section 5.5: a peer that answers with the tls-id it had keeps the association; nothing moves, and
    // the offerer goes on with the certificate it had.
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task Renewal_ThePeerDeclines_KeepsTheAssociation()
    {
        InMemoryIceNetwork network = new();
        using var first = RtcCertificate.Generate();
        using var rotated = RtcCertificate.Generate();
        using var other = RtcCertificate.Generate();
        await using PeerConnection a = Peer(network, "10.0.0.1", 0xAAAA_0001, first);
        await using PeerConnection b = Peer(network, "10.0.0.2", 0xBBBB_0001, other);
        SdpDescription firstAnswer = await ConnectAsync(a, b);
        bool renewed = false;
        a.DtlsAssociationRenewed += (_, _) => renewed = true;

        b.SetRemoteDescription(a.RenewDtlsAssociation(rotated), SdpType.Offer);
        SdpDescription answer = b.CreateAnswer();
        SdpDescription kept = answer with
        {
            Media =
            [
                answer.Media[0] with
                {
                    TlsId = firstAnswer.Media[0].TlsId,
                },
                .. answer.Media.Skip(1),
            ],
        };
        a.SetRemoteDescription(kept, SdpType.Answer);

        Assert.AreEqual(first.Fingerprint, a.LocalFingerprint);
        await FlowsAsync(a, b, 0xAAAA_0001);
        Assert.IsFalse(renewed);
    }

    // The certificate kept for a declined renewal is that of the association that runs, however often it was offered anew.
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task Renewal_OfferedTwiceAndDeclined_KeepsTheFirstCertificate()
    {
        InMemoryIceNetwork network = new();
        using var first = RtcCertificate.Generate();
        using var second = RtcCertificate.Generate();
        using var third = RtcCertificate.Generate();
        await using PeerConnection a = Peer(network, "10.0.0.1", 0xAAAA_0001, first);
        await using PeerConnection b = Peer(network, "10.0.0.2", 0xBBBB_0001, first);
        SdpDescription firstAnswer = await ConnectAsync(a, b);

        _ = a.RenewDtlsAssociation(second);
        b.SetRemoteDescription(a.RenewDtlsAssociation(third), SdpType.Offer);
        SdpDescription answer = b.CreateAnswer();
        a.SetRemoteDescription(
            answer with
            {
                Media = [answer.Media[0] with { TlsId = firstAnswer.Media[0].TlsId }],
            },
            SdpType.Answer
        );

        Assert.AreEqual(first.Fingerprint, a.LocalFingerprint);
        await FlowsAsync(a, b, 0xAAAA_0001);
    }

    // After close_notify the peer sends nothing more (RFC 9846 section 6.1): the other side closes at once,
    // long before ICE consent runs out (30 s, RFC 7675 section 5.1).
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task PeerCloses_TheOtherSideClosesToo()
    {
        InMemoryIceNetwork network = new();
        using var certificate = RtcCertificate.Generate();
        await using PeerConnection a = Peer(network, "10.0.0.1", 0xAAAA_0001, certificate);
        await using PeerConnection b = Peer(network, "10.0.0.2", 0xBBBB_0001, certificate);
        _ = await ConnectAsync(a, b);
        Task closed = ClosedAsync(b);

        await a.DisposeAsync();

        await closed.WaitAsync(
            TimeSpan.FromSeconds(5),
            TimeProvider.System,
            TestContext.CancellationToken
        );
    }

    // The old association's close after a renewal says nothing about the new one (RFC 8842 section 5.5).
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task PeerCloses_AfterARenewal_TheOtherSideClosesToo()
    {
        InMemoryIceNetwork network = new();
        using var certificate = RtcCertificate.Generate();
        await using PeerConnection a = Peer(network, "10.0.0.1", 0xAAAA_0001, certificate);
        await using PeerConnection b = Peer(network, "10.0.0.2", 0xBBBB_0001, certificate);
        _ = await ConnectAsync(a, b);
        TaskCompletionSource aRenewed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource bRenewed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        a.DtlsAssociationRenewed += (_, _) => aRenewed.TrySetResult();
        b.DtlsAssociationRenewed += (_, _) => bRenewed.TrySetResult();
        b.SetRemoteDescription(a.RenewDtlsAssociation(), SdpType.Offer);
        a.SetRemoteDescription(b.CreateAnswer(), SdpType.Answer);
        await Task.WhenAll(aRenewed.Task, bRenewed.Task);
        await FlowsAsync(a, b, 0xAAAA_0001);
        Assert.AreEqual(PeerConnectionState.Connected, b.State);
        Task closed = ClosedAsync(b);

        await a.DisposeAsync();

        await closed.WaitAsync(
            TimeSpan.FromSeconds(5),
            TimeProvider.System,
            TestContext.CancellationToken
        );
    }

    // W3C WebRTC: with [[IsClosed]] set, descriptions are refused. Candidates still on their way are not an error.
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task AfterClosing_DescriptionsAreRefused_AndCandidatesIgnored()
    {
        InMemoryIceNetwork network = new();
        using var certificate = RtcCertificate.Generate();
        PeerConnection a = Peer(network, "10.0.0.1", 0xAAAA_0001, certificate);
        await using PeerConnection b = Peer(network, "10.0.0.2", 0xBBBB_0001, certificate);
        IceCandidate? candidate = null;
        b.LocalIceCandidate += (_, item) => candidate = item;
        SdpDescription answer = await ConnectAsync(a, b);

        await Task.WhenAll(a.DisposeAsync().AsTask(), a.DisposeAsync().AsTask());

        _ = Assert.ThrowsExactly<ObjectDisposedException>(a.CreateOffer);
        _ = Assert.ThrowsExactly<ObjectDisposedException>(a.CreateAnswer);
        _ = Assert.ThrowsExactly<ObjectDisposedException>(a.RestartIce);
        _ = Assert.ThrowsExactly<ObjectDisposedException>(() => a.RenewDtlsAssociation());
        _ = Assert.ThrowsExactly<ObjectDisposedException>(() =>
            a.SetRemoteDescription(answer, SdpType.Answer)
        );
        Assert.IsNotNull(candidate);
        a.AddRemoteIceCandidate(candidate.Value);
        a.EndRemoteIceCandidates();
        a.TriggerNetworkRecovery();
        Assert.AreEqual(PeerConnectionState.Closed, a.State);
    }

    private static Task ClosedAsync(PeerConnection connection)
    {
        TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.StateChanged += (_, state) =>
        {
            if (state == PeerConnectionState.Closed)
            {
                closed.TrySetResult();
            }
        };
        return closed.Task;
    }

    private static PeerConnection Peer(
        InMemoryIceNetwork network,
        string address,
        uint ssrc,
        RtcCertificate certificate
    ) =>
        new(
            new PeerConnectionOptions
            {
                Media = [new MediaLine("0", SdpMediaKind.Video, ssrc, [_h264])],
                SocketFactory = network.Factory(IPAddress.Parse(address)),
            },
            certificate
        );

    // RTP sent from one side arrives at the other.
    private async Task FlowsAsync(PeerConnection from, PeerConnection to, uint ssrc)
    {
        TaskCompletionSource arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRtp(object? sender, ReceivedRtpPacket packet)
        {
            if (packet.Header.Ssrc == ssrc)
            {
                arrived.TrySetResult();
            }
        }

        to.RtpReceived += OnRtp;
        using PeriodicTimer frames = new(TimeSpan.FromMilliseconds(20), TimeProvider.System);
        for (uint i = 0; !arrived.Task.IsCompleted && i < 500; i++)
        {
            _ = await frames.WaitForNextTickAsync(TestContext.CancellationToken);
            _ = from.TrySendRtp(96, ssrc, i * 3000, marker: true, [0x65, 1, 2, 3]);
        }

        await arrived.Task.WaitAsync(
            TimeSpan.FromSeconds(10),
            TimeProvider.System,
            TestContext.CancellationToken
        );
        to.RtpReceived -= OnRtp;
    }

    private async Task<SdpDescription> ConnectAsync(PeerConnection a, PeerConnection b)
    {
        a.LocalIceCandidate += (_, item) => b.AddRemoteIceCandidate(item);
        b.LocalIceCandidate += (_, item) => a.AddRemoteIceCandidate(item);
        TaskCompletionSource connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int up = 0;
        void OnState(object? source, PeerConnectionState state)
        {
            if (state == PeerConnectionState.Connected && Interlocked.Increment(ref up) == 2)
            {
                connected.TrySetResult();
            }
        }

        a.StateChanged += OnState;
        b.StateChanged += OnState;
        b.SetRemoteDescription(a.CreateOffer(), SdpType.Offer);
        SdpDescription answer = b.CreateAnswer();
        a.SetRemoteDescription(answer, SdpType.Answer);
        await connected.Task.WaitAsync(
            TimeSpan.FromSeconds(30),
            TimeProvider.System,
            TestContext.CancellationToken
        );
        a.StateChanged -= OnState;
        b.StateChanged -= OnState;
        return answer;
    }
}
