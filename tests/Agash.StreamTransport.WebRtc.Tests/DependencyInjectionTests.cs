using System.Net;
using System.Security.Cryptography;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Sdp;
using Agash.StreamTransport.WebRtc.Transport;
using Microsoft.Extensions.DependencyInjection;

namespace Agash.StreamTransport.WebRtc.Tests;

[TestClass]
public sealed class DependencyInjectionTests
{
    // Negotiation only: ICE starts with the offer and gathers here, never on the machine's interfaces.
    private static readonly InMemoryIceNetwork _offlineNetwork = new();

    [TestMethod]
    public async Task AddStreamTransportWebRtc_ResolvesFactoryAndCreatesPeerConnection()
    {
        var services = new ServiceCollection();
        services.AddStreamTransportWebRtc(scream => scream.MaxBitrateBps = 12_000_000);
        await using ServiceProvider provider = services.BuildServiceProvider();

        RtcCertificate certificate = provider.GetRequiredService<RtcCertificate>();
        Assert.AreEqual(HashAlgorithmName.SHA256, certificate.Fingerprint.Algorithm);
        Assert.AreSame(certificate, provider.GetRequiredService<RtcCertificate>());

        PeerConnectionFactory factory = provider.GetRequiredService<PeerConnectionFactory>();
        var options = new PeerConnectionOptions
        {
            SocketFactory = _offlineNetwork.Factory(IPAddress.Parse("10.0.0.1")),
            Media =
            [
                new MediaLine(
                    "0",
                    SdpMediaKind.Audio,
                    0x1234,
                    [new SdpCodec(111, "opus", 48000, 2, FormatParameters: null, [])]
                ),
            ],
        };
        await using PeerConnection pc = factory.Create(options);

        SdpDescription offer = pc.CreateOffer();
        Assert.HasCount(1, offer.Media);
        Assert.AreEqual(certificate.Fingerprint, offer.Media[0].Fingerprints[0]);
        Assert.IsGreaterThan(
            0,
            pc.CurrentCapacity.TargetBitsPerSecond,
            "the connection runs the registered congestion controller"
        );

        ICongestionController controller = provider.GetRequiredService<ICongestionController>();
        Assert.IsInstanceOfType<ScreamCongestionController>(controller);
        Assert.IsGreaterThan(0, controller.Current.TargetBitsPerSecond);
        Assert.IsGreaterThanOrEqualTo(
            controller.Current.TargetBitsPerSecond,
            controller.Current.PacingBitsPerSecond
        );
    }

    [TestMethod]
    public void AddStreamTransportWebRtc_KeepsAHostsTimeProvider()
    {
        var services = new ServiceCollection();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        services.AddSingleton<TimeProvider>(clock);
        services.AddStreamTransportWebRtc();
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.AreSame(clock, provider.GetRequiredService<TimeProvider>());
    }
}
