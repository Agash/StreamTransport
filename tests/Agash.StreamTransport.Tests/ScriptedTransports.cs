#pragma warning disable IDE0032 // Interlocked counts these from several threads, which a property cannot be passed to.
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Transport;

namespace Agash.StreamTransport.Tests;

// Transports that connect as the test says and count how many of them were closed.
internal sealed class ScriptedTransports(
    Func<ISignalingChannel, CancellationToken, Task<NegotiatedMedia>> connect
) : IMediaTransportFactory
{
    private readonly Func<ISignalingChannel, CancellationToken, Task<NegotiatedMedia>> _connect =
        connect;
    private int _closed;

    public int Closed => Volatile.Read(ref _closed);

    public ISessionDescriptionFormat DescriptionFormat => WebRtcSessionDescriptionFormat.Instance;

    public IMediaTransport Create(
        ISignalingChannel signaling,
        MediaSessionRole role,
        MediaTransportOptions options
    ) => new Transport(this, signaling);

    private sealed class Transport(ScriptedTransports owner, ISignalingChannel signaling)
        : IMediaTransport
    {
        public event EventHandler<TransportState>? StateChanged
        {
            add { }
            remove { }
        }

        public event EventHandler<CapacityEstimate>? CapacityChanged
        {
            add { }
            remove { }
        }

        public event EventHandler? KeyframeRequested
        {
            add { }
            remove { }
        }

        public event EventHandler<CircuitBreakerState>? CircuitBreakerChanged
        {
            add { }
            remove { }
        }

        public TransportState State => TransportState.New;

        public CapacityEstimate Capacity => default;

        public MediaRoute? Route => null;

        public TransportStatistics Statistics => default;

        public Task<NegotiatedMedia> ConnectAsync(
            MediaOffer offer,
            IReceivedMediaConsumer receiver,
            CancellationToken cancellationToken = default
        ) => owner._connect(signaling, cancellationToken);

        public long SentBytes(TrafficClass trafficClass) => 0;

        public bool TrySendVideo(
            in EncodedVideoFrame frame,
            NtpTime? capture,
            FrameSendTiming? timing
        ) => false;

        public bool TrySendAudio(in EncodedAudioFrame frame, NtpTime? capture) => false;

        public void RequestKeyframe() { }

        public ValueTask<bool> RequestReceiveLimitAsync(
            long? bitsPerSecond,
            CancellationToken cancellationToken = default
        ) => ValueTask.FromResult(false);

        public bool TryResume() => false;

        public Task RestartAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            _ = Interlocked.Increment(ref owner._closed);
            return ValueTask.CompletedTask;
        }
    }
}
