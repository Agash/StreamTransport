using Agash.StreamTransport.Media;
using Microsoft.Extensions.DependencyInjection;

namespace Agash.StreamTransport.Tests;

/// <summary>
/// Candidates are trickled after the description they belong to (RFC 8838 section 9), also when a restart starts a
/// new ICE session: one sent earlier would be taken for the session before.
/// </summary>
[TestClass]
public sealed class TrickleOrderTests(TestContext context)
{
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task Candidates_FollowTheirDescription_AlsoAfterARestart()
    {
        await using ServiceProvider services = MediaServices.Create();
        IMediaSessionFactory factory = services.GetRequiredService<IMediaSessionFactory>();
        MediaSessionOptions options = MediaServices.Loopback(new MediaSessionOptions());
        (LoopbackSignaling offer, LoopbackSignaling answer) = LoopbackSignaling.Pair();
        await using (offer)
        await using (answer)
        {
            await using IMediaSession sender = factory.Create(
                offer,
                MediaSessionRole.Offerer,
                new MediaEndpoints { AudioSource = new ToneSource() },
                options
            );
            await using IMediaSession receiver = factory.Create(
                answer,
                MediaSessionRole.Answerer,
                new MediaEndpoints { AudioSink = new RecordingAudioSink(target: 1) },
                options
            );
            await receiver.StartAsync(context.CancellationToken);
            await sender.StartAsync(context.CancellationToken);
            await Task.WhenAll(sender.Connected, receiver.Connected)
                .WaitAsync(context.CancellationToken);

            Assert.IsInstanceOfType<SessionDescription>(offer.Sent.First());
            Assert.IsInstanceOfType<SessionDescription>(answer.Sent.First());
            Assert.IsGreaterThan(1, offer.Sent.Count, "candidates were trickled");

            int before = offer.Sent.Count;
            await sender.RestartTransportAsync(context.CancellationToken);

            Assert.IsInstanceOfType<SessionDescription>(offer.Sent.ElementAt(before));
        }
    }
}
