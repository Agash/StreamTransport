#pragma warning disable CA1506 // The smoke test touches one of everything on purpose.
using System.Globalization;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc;
using Agash.StreamTransport.WebRtc.Sdp;

// A NativeAOT smoke test for the first-party WebRTC stack: two peer connections negotiate over loopback,
// complete ICE -> DTLS-SRTP, and exchange an encrypted RTP packet. If this runs as an AOT single-file
// binary, the stack (including Dtls.Core and the SCReAM controller) is AOT-safe end to end.
var opusCodec = new SdpCodec(111, "opus", 48000, 2, FormatParameters: null, []);
PeerConnectionOptions Options(uint ssrc) =>
    new()
    {
        IncludeLoopback = true,
        Media = [new MediaLine("0", SdpMediaKind.Audio, ssrc, [opusCodec])],
    };

using var certificate = RtcCertificate.Generate();
await using var offerer = new PeerConnection(Options(0x1111_1111), certificate);
await using var answerer = new PeerConnection(Options(0x2222_2222), certificate);

offerer.LocalIceCandidate += (_, item) => answerer.AddRemoteIceCandidate(item);
answerer.LocalIceCandidate += (_, item) => offerer.AddRemoteIceCandidate(item);

var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
int count = 0;
void OnState(object? source, PeerConnectionState s)
{
    if (s == PeerConnectionState.Connected && Interlocked.Increment(ref count) == 2)
    {
        connected.TrySetResult();
    }
}

offerer.StateChanged += OnState;
answerer.StateChanged += OnState;

var received = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
answerer.RtpReceived += (_, packet) => received.TrySetResult(packet.Payload.ToArray());

// Exercise the SCReAM controller too (pure AOT-safe math), so it's covered by this binary.
var controller = new ScreamCongestionController();
_ = controller.OnTick(TimeSpan.Zero);

long started = TimeProvider.System.GetTimestamp();
SdpDescription offer = offerer.CreateOffer();
answerer.SetRemoteDescription(offer, SdpType.Offer);
offerer.SetRemoteDescription(answerer.CreateAnswer(), SdpType.Answer);

try
{
    await Task.WhenAll(connected.Task, AwaitFirstRtpAsync())
        .WaitAsync(TimeSpan.FromSeconds(20), TimeProvider.System);
}
catch (TimeoutException)
{
    Console.WriteLine("NATIVE-AOT-FAIL: timed out before connect/media");
    return 1;
}

Console.WriteLine(
    string.Create(
        CultureInfo.InvariantCulture,
        $"NATIVE-AOT-OK: connected + encrypted RTP delivered in {TimeProvider.System.GetElapsedTime(started).TotalMilliseconds:0} ms (controller {controller.Current.TargetBitsPerSecond} bps)"
    )
);
return 0;

async Task AwaitFirstRtpAsync()
{
    await connected.Task.ConfigureAwait(false);
    byte[] payload = [0xCA, 0xFE, 0xBA, 0xBE];
    if (!offerer.TrySendRtp(111, 0x1111_1111, rtpTimestamp: 0, marker: true, payload))
    {
        throw new InvalidOperationException("SRTP was not established");
    }

    byte[] got = await received.Task.ConfigureAwait(false);
    if (!got.AsSpan().SequenceEqual(payload))
    {
        throw new InvalidOperationException("payload mismatch");
    }
}
