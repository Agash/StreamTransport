using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Agash.StreamTransport.Stun;

namespace Agash.StreamTransport.Tests;

[TestClass]
public sealed class SignalingProtocolTests
{
    [TestMethod]
    public void SignalingJson_RoundTrips_PreservingTypeAndFields()
    {
        var welcome = new WelcomeMessage(
            new PeerId(7),
            new RoomState(
                new RoomCode("abcdef"),
                [new PeerInfo(new PeerId(3), PeerRole.Publisher)],
                [
                    new IceServer(["stun:host:3478"]),
                    new IceServer(["turn:host:3478"], "user", "cred"),
                ]
            )
        );

        string json = SignalingJson.Serialize(welcome);
        var back = SignalingJson.Deserialize(json) as WelcomeMessage;

        Assert.IsNotNull(back);
        // ! The test fails here when there is none.
        Assert.AreEqual(new PeerId(7), back.PeerId);
        Assert.AreEqual(new RoomCode("abcdef"), back.RoomState.Code);
        Assert.AreEqual(PeerRole.Publisher, back.RoomState.Peers[0].Role);
        Assert.AreEqual("turn:host:3478", back.RoomState.IceServers[1].Urls[0]);
        Assert.AreEqual("cred", back.RoomState.IceServers[1].Credential);
    }

    [TestMethod]
    public void SignalingJson_PeerIdIsNumber_RoomCodeIsString_DiscriminatorIsType()
    {
        string json = SignalingJson.Serialize(
            new HelloMessage(1, PeerRole.Subscriber, new RoomCode("xyz"))
        );

        Assert.Contains("\"type\":\"hello\"", json);
        Assert.Contains("\"room\":\"xyz\"", json);
        Assert.Contains("\"role\":\"subscriber\"", json);
    }

    [TestMethod]
    public void SignalingJson_RoundTrips_PeerControlMessage()
    {
        string json = SignalingJson.Serialize(
            new PeerControlMessage("stream.alpha", "1", To: new PeerId(3))
        );
        Assert.Contains("\"type\":\"peer_control\"", json);

        var back = SignalingJson.Deserialize(json) as PeerControlMessage;
        Assert.IsNotNull(back);
        // ! The test fails here when there is none.
        Assert.AreEqual("stream.alpha", back.Topic);
        Assert.AreEqual("1", back.Payload);
        Assert.AreEqual(new PeerId(3), back.To);
        Assert.IsNull(back.From);
    }

    [TestMethod]
    public void Coturn_MintsTurnRestEphemeralCredentials()
    {
        const string Secret = "topsecret";
        var clock = new FixedClock(DateTimeOffset.FromUnixTimeSeconds(1_000_000));
        var provider = new CoturnSharedSecretIceServerProvider(
            stunUrls: ["stun:turn.example.com:3478"],
            turnUrls: ["turn:turn.example.com:3478?transport=udp"],
            sharedSecret: Secret,
            credentialLifetime: TimeSpan.FromSeconds(600),
            timeProvider: clock
        );

        IReadOnlyList<IceServer> servers = provider.GetIceServersForPeer();

        IceServer turn = servers.Single(s =>
            s.Urls[0].StartsWith("turn:", StringComparison.Ordinal)
        );
        Assert.AreEqual("1000600", turn.Username, "username is the unix expiry (now + lifetime).");

        string expected = Convert.ToBase64String(
#pragma warning disable CA5350 // coturn's shared-secret credentials are HMAC-SHA1.
            HMACSHA1.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes("1000600"))
#pragma warning restore CA5350
        );
        Assert.AreEqual(expected, turn.Credential);
        Assert.Contains(
            s => s.Urls[0].StartsWith("stun:", StringComparison.Ordinal),
            servers,
            "STUN is advertised too."
        );
    }

    [TestMethod]
    public void Deserialize_FieldSentTwice_IsRefused() =>
        Assert.ThrowsExactly<JsonException>(() =>
            SignalingJson.Deserialize("""{"type":"peer_left","peerId":"a","peerId":"b"}""")
        );

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
