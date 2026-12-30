#pragma warning disable IDE0032 // Interlocked counts it, which a property cannot be passed to.
using System.Net;
using System.Threading.Channels;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;
using Agash.StreamTransport.WebRtc.Transport;
using Microsoft.Extensions.DependencyInjection;

namespace Agash.StreamTransport.WebRtc.Tests;

// What a transport puts on its signaling channel, and what is left of it when it closes while connecting.
[TestClass]
public sealed class DescriptionExchangeTests(TestContext context)
{
    private static readonly MediaOffer _offer = new(
        Video: new VideoOffer(
            [new VideoCodecOffer(new VideoCodecFormat(VideoCodecId.H264), [AlphaLayout.None])],
            Sends: true,
            Receives: true
        ),
        Audio: new AudioOffer(
            [new AudioCodecFormat(AudioCodecId.Opus)],
            Sends: true,
            Receives: true
        )
    );

    // RFC 9429 section 3.5.2.1: a candidate names its media section by MID and by m-line index; with BUNDLE that is the
    // tagged one. A browser that numbers its sections otherwise finds it by either.
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task Candidates_NameTheTaggedSection()
    {
        await using ServiceProvider provider = Services();
        InMemoryIceNetwork network = new();
        await using Wire offerer = new();
        await using IMediaTransport offering = Create(
            provider,
            network,
            "10.0.0.1",
            offerer,
            MediaSessionRole.Offerer
        );
        Task connecting = offering.ConnectAsync(_offer, new Nothing(), context.CancellationToken);
        SdpDescription offer = Parsed(await offerer.NextDescriptionAsync(context));
        AssertNames(offer, await offerer.NextCandidateAsync(context));

        // The same media as a browser may offer it, with other MIDs and the second section tagged.
        SdpDescription renamed = offer with
        {
            BundleGroup = ["sound", "picture"],
            Media =
            [
                offer.Media[0] with
                {
                    Mid = offer.Media[0].Kind == SdpMediaKind.Audio ? "sound" : "picture",
                },
                offer.Media[1] with
                {
                    Mid = offer.Media[1].Kind == SdpMediaKind.Audio ? "sound" : "picture",
                },
            ],
        };
        await using Wire answerer = new();
        await using IMediaTransport answering = Create(
            provider,
            network,
            "10.0.0.2",
            answerer,
            MediaSessionRole.Answerer
        );
        _ = answering.ConnectAsync(_offer, new Nothing(), context.CancellationToken);
        ISignalingReceiver receiver = await answerer.Receiver.Task;
        await receiver.OnDescriptionAsync(
            new SessionDescription(SdpKind.Offer, SdpWriter.Write(renamed)),
            context.CancellationToken
        );
        SdpDescription answer = Parsed(await answerer.NextDescriptionAsync(context));
        IceCandidateInit candidate = await answerer.NextCandidateAsync(context);

        Assert.AreEqual("sound", candidate.SdpMid);
        AssertNames(answer, candidate);
        await offering.DisposeAsync();
        await Assert.ThrowsAsync<Exception>(() => connecting);
    }

    [TestMethod]
    public async Task ConnectAsync_AfterClosing_MakesNoConnection()
    {
        await using ServiceProvider provider = Services();
        InMemoryIceNetwork network = new();
        await using Wire wire = new();
        IMediaTransport transport = Create(
            provider,
            network,
            "10.0.0.1",
            wire,
            MediaSessionRole.Offerer
        );
        await transport.DisposeAsync();

        _ = await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() =>
            transport.ConnectAsync(_offer, new Nothing(), context.CancellationToken)
        );

        Assert.AreEqual(TransportState.New, transport.State);
        Assert.IsFalse(wire.Receiver.Task.IsCompleted, "nothing was signaled");
        Assert.IsEmpty(network.BoundOn(IPAddress.Parse("10.0.0.1")));
    }

    // The channel answers only after the transport has closed: what it registered is let go of at once.
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task Dispose_WhileTheChannelConnects_ReleasesItsRegistration()
    {
        await using ServiceProvider provider = Services();
        InMemoryIceNetwork network = new();
        await using Wire wire = new() { Opened = new TaskCompletionSource() };
        IMediaTransport transport = Create(
            provider,
            network,
            "10.0.0.1",
            wire,
            MediaSessionRole.Answerer
        );
        Task connecting = transport.ConnectAsync(_offer, new Nothing(), context.CancellationToken);
        _ = await wire.Receiver.Task;

        await transport.DisposeAsync();
        Assert.AreEqual(0, wire.Released);
        wire.Opened.SetResult();

        await Assert.ThrowsAsync<Exception>(() => connecting);
        Assert.AreEqual(1, wire.Released);
        Assert.IsEmpty(network.BoundOn(IPAddress.Parse("10.0.0.1")));
    }

    private static ServiceProvider Services()
    {
        ServiceCollection services = new();
        services.AddStreamTransportWebRtc();
        return services.BuildServiceProvider();
    }

    private static IMediaTransport Create(
        ServiceProvider provider,
        InMemoryIceNetwork network,
        string address,
        Wire wire,
        MediaSessionRole role
    ) =>
        provider
            .GetRequiredService<IMediaTransportFactory>()
            .Create(
                wire,
                role,
                new WebRtcTransportOptions
                {
                    SocketFactory = network.Factory(IPAddress.Parse(address)),
                }
            );

    private static SdpDescription Parsed(SessionDescription description)
    {
        Assert.IsTrue(SdpReader.TryParse(description.Sdp, out SdpDescription? parsed));
        return parsed;
    }

    private static void AssertNames(SdpDescription description, IceCandidateInit candidate)
    {
        Assert.AreEqual(description.TransportSection.Mid, candidate.SdpMid);
        Assert.IsNotNull(candidate.SdpMLineIndex);
        Assert.AreEqual(candidate.SdpMid, description.Media[candidate.SdpMLineIndex.Value].Mid);
    }

    // A signaling channel whose messages the test reads.
    private sealed class Wire : ISignalingChannel
    {
        private readonly Channel<SessionDescription> _descriptions =
            Channel.CreateUnbounded<SessionDescription>();

        private readonly Channel<IceCandidateInit> _candidates =
            Channel.CreateUnbounded<IceCandidateInit>();

        private int _released;

        public TaskCompletionSource<ISignalingReceiver> Receiver { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource? Opened { get; init; }

        public int Released => Volatile.Read(ref _released);

        public Task<SessionDescription> NextDescriptionAsync(TestContext context) =>
            _descriptions.Reader.ReadAsync(context.CancellationToken).AsTask();

        public Task<IceCandidateInit> NextCandidateAsync(TestContext context) =>
            _candidates.Reader.ReadAsync(context.CancellationToken).AsTask();

        public Task SendDescriptionAsync(
            SessionDescription description,
            CancellationToken cancellationToken = default
        ) => _descriptions.Writer.WriteAsync(description, cancellationToken).AsTask();

        public Task SendCandidateAsync(
            IceCandidateInit candidate,
            CancellationToken cancellationToken = default
        ) => _candidates.Writer.WriteAsync(candidate, cancellationToken).AsTask();

        public async ValueTask<IDisposable> ConnectAsync(
            ISignalingReceiver receiver,
            CancellationToken cancellationToken = default
        )
        {
            _ = Receiver.TrySetResult(receiver);
            if (Opened is { } opened)
            {
                await opened.Task.WaitAsync(cancellationToken);
            }

            return new Registration(this);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private sealed class Registration(Wire wire) : IDisposable
        {
            public void Dispose() => Interlocked.Increment(ref wire._released);
        }
    }

    private sealed class Nothing : IReceivedMediaConsumer
    {
        public void OnVideoFrame(
            EncodedFrameBuffer frame,
            bool keyframe,
            NtpTime? capture,
            VideoReceiveTiming? timing,
            VideoOrientation orientation
        ) => frame.Dispose();

        public void OnAudioPacket(
            EncodedFrameBuffer packet,
            long sequence,
            TimeSpan position,
            NtpTime? capture,
            AudioLevel? level
        ) => packet.Dispose();
    }
}
