using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>
/// Received video: RTP into a frame buffer that reorders it and hands over complete frames, asking for a keyframe when
/// a frame cannot be completed or a gap outlasts the time NACK and RTX get to fill it. Packets and reports come from
/// the connection's receive thread; a keyframe may be asked for from any.
/// </summary>
/// <param name="format">The payload format.</param>
/// <param name="connection">The connection.</param>
/// <param name="consumer">Takes the frames.</param>
/// <param name="time">The clock.</param>
internal sealed class VideoReceiver(
    RtpPayloadFormat format,
    PeerConnection connection,
    IReceivedMediaConsumer consumer,
    TimeProvider time
) : IDisposable
{
    // At most one keyframe request per interval, so a burst of loss is not a burst of requests.
    private static readonly TimeSpan _keyframeRequestInterval = TimeSpan.FromMilliseconds(250);

    // How long a sequence gap may wait for NACK and RTX to fill it before a keyframe is requested.
    private static readonly TimeSpan _gapPatience = TimeSpan.FromMilliseconds(100);

    private readonly Lock _keyframeGate = new();
    private readonly RtpFrameBuffer _buffer = new(format);
    private readonly List<RtpFrameBuffer.AssembledFrame> _completed = [];
    private readonly RtpClockAligner _aligner = new(new ClockRate(format.ClockRate));

    // Frames still arriving, by RTP timestamp: when their first and last packets came, and the timing
    // the last one carried. A frame that never completes leaves its entry behind, cleared in bulk.
    private readonly Dictionary<uint, Arrival> _arrivals = [];
    private bool _captureTimes;
    private long? _gapSince;
    private PlayoutDelay? _playoutDelay;
    private uint _ssrc;
    private long? _lastKeyframeRequest;

    // TS 26.114 section 7.4.5: an orientation holds until the sender signals another.
    private VideoOrientation _orientation;

    /// <summary>Gets the stream's SSRC, once a packet has arrived.</summary>
    public uint? Ssrc => Volatile.Read(ref _ssrc) is var ssrc and not 0 ? ssrc : null;

    /// <summary>Takes a packet.</summary>
    /// <param name="header">Its header.</param>
    /// <param name="payload">Its payload.</param>
    public void OnPacket(in RtpHeader header, ReadOnlySpan<byte> payload)
    {
        Volatile.Write(ref _ssrc, header.Ssrc);
        var arrived = NtpTime.From(time.GetUtcNow());
        if (_arrivals.Count > 64)
        {
            _arrivals.Clear();
        }

        _arrivals[header.Timestamp] = _arrivals.TryGetValue(header.Timestamp, out Arrival seen)
            ? seen with
            {
                Last = arrived,
                Timing = header.Extensions.VideoTiming ?? seen.Timing,
            }
            : new Arrival(arrived, arrived, header.Extensions.VideoTiming);

        if (header.AbsoluteCaptureTimeNtp is { } ntp and not 0)
        {
            _captureTimes = true;
            _aligner.Record(new NtpTime(ntp), header.Timestamp);
        }

        if (header.Extensions.VideoOrientation is { } cvo)
        {
            _orientation = MediaExtensionValues.FromCvo(cvo);
        }

        if (header.Extensions.PlayoutDelay is { } asked && asked != _playoutDelay)
        {
            _playoutDelay = asked;
            consumer.OnPlayoutDelayRequested(new PlayoutDelayRange(asked.Minimum, asked.Maximum));
        }

        _completed.Clear();
        bool required = _buffer.Insert(
            header.SequenceNumber,
            header.Timestamp,
            header.Marker,
            payload,
            _completed
        );
        if (_completed.Count > 0 && _buffer.LastCompleted is { } last)
        {
            connection.ForgetMissing(header.Ssrc, last);
        }

        foreach (RtpFrameBuffer.AssembledFrame frame in _completed)
        {
            NtpTime? capture = _aligner.TryGetCapture(frame.Timestamp, out NtpTime at) ? at : null;
            VideoReceiveTiming? timing =
                _arrivals.Remove(frame.Timestamp, out Arrival arrival) && arrival.Timing is { } sent
                    ? new VideoReceiveTiming(
                        (FrameTimingReasons)sent.Flags,
                        TimeSpan.FromMilliseconds(sent.EncodeStart),
                        TimeSpan.FromMilliseconds(sent.EncodeFinish),
                        TimeSpan.FromMilliseconds(sent.PacketizationFinish),
                        TimeSpan.FromMilliseconds(sent.PacerExit),
                        arrival.First,
                        arrival.Last
                    )
                    : null;
            consumer.OnVideoFrame(frame.Frame, frame.IsKeyframe, capture, timing, _orientation);
        }

        long now = time.GetTimestamp();
        if (_buffer.HasUnresolvedGap)
        {
            _gapSince ??= now;
            required |= time.GetElapsedTime(_gapSince.Value, now) >= _gapPatience;
        }
        else
        {
            _gapSince = null;
        }

        if (required)
        {
            _gapSince = null;
            RequestKeyframe();
        }
    }

    /// <summary>
    /// Takes a sender report, which maps the stream's RTP clock to the sender's wall clock: the capture-time anchor
    /// when the packets carry no abs-capture-time (as from a browser).
    /// </summary>
    /// <param name="ntp">The report's wall clock time.</param>
    /// <param name="rtpTimestamp">The RTP timestamp that corresponds to it.</param>
    public void OnSenderReport(NtpTime ntp, uint rtpTimestamp)
    {
        if (!_captureTimes)
        {
            _aligner.Record(ntp, rtpTimestamp);
        }
    }

    /// <summary>Asks the peer for a keyframe, unless one was asked for just now.</summary>
    public void RequestKeyframe()
    {
        lock (_keyframeGate)
        {
            long now = time.GetTimestamp();
            if (
                Ssrc is not { } ssrc
                || (
                    _lastKeyframeRequest is { } last
                    && time.GetElapsedTime(last, now) < _keyframeRequestInterval
                )
            )
            {
                return;
            }

            _lastKeyframeRequest = now;
            _ = connection.RequestKeyframeAsync(ssrc, CancellationToken.None).AsTask();
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _buffer.Dispose();

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Arrival(NtpTime First, NtpTime Last, VideoTiming? Timing);
}
