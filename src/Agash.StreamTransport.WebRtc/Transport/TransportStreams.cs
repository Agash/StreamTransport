using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Rtp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>
/// The streams of what was agreed: a writer for each kind sent and a receiver for each kind taken, over one connection.
/// </summary>
internal sealed partial class TransportStreams : IDisposable
{
    private readonly PeerConnection _connection;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly LateVideo _late = new();
    private readonly RtpStreamWriter? _videoWriter;
    private readonly RtpStreamWriter? _audioWriter;
    private readonly VideoReceiver? _videoReceiver;
    private readonly AudioReceiver? _audioReceiver;
    private readonly int? _videoPayloadType;
    private readonly int? _audioPayloadType;

    /// <summary>Initializes a new instance of the <see cref="TransportStreams"/> class.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="offer">What this side sends and takes.</param>
    /// <param name="agreed">What was agreed.</param>
    /// <param name="playoutDelay">The playout delay asked of the peer; null for none.</param>
    /// <param name="consumer">Takes what is received.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Logging.</param>
    public TransportStreams(
        PeerConnection connection,
        MediaOffer offer,
        AgreedMedia agreed,
        PlayoutDelayRange? playoutDelay,
        IReceivedMediaConsumer consumer,
        TimeProvider time,
        ILogger logger
    )
    {
        _connection = connection;
        _time = time;
        _logger = logger;
        if (agreed.Video is { } video)
        {
            _videoPayloadType = video.Local.PayloadType;
            _videoWriter = offer.Video is { Sends: true } ? Writer(video, playoutDelay) : null;
            _videoReceiver = offer.Video is { Receives: true }
                ? new VideoReceiver(video.Format, connection, consumer, time)
                : null;
        }

        if (agreed.Audio is { } audio)
        {
            _audioPayloadType = audio.Local.PayloadType;
            _audioWriter = offer.Audio is { Sends: true } ? Writer(audio) : null;
            _audioReceiver = offer.Audio is { Receives: true }
                ? new AudioReceiver(new ClockRate(audio.Format.ClockRate), connection, consumer)
                : null;
        }
    }

    /// <summary>Raised when video waited too long to be sent and a keyframe is to replace it.</summary>
    public event EventHandler? KeyframeWanted;

    /// <summary>Gets the received video's SSRC, once a packet has arrived.</summary>
    public uint? ReceivedVideoSsrc => _videoReceiver?.Ssrc;

    /// <summary>Sends an encoded picture, unless video has fallen too far behind.</summary>
    /// <param name="frame">The picture.</param>
    /// <param name="capture">When it was captured, on this side's wall clock.</param>
    /// <param name="timing">Its encode timing when it is a timing frame.</param>
    /// <returns>Whether the connection took it.</returns>
    public bool TrySend(in EncodedVideoFrame frame, NtpTime? capture, FrameSendTiming? timing)
    {
        if (_videoWriter is null)
        {
            return false;
        }

        switch (
            _late.Next(
                frame.Keyframe,
                frame.Data.Length,
                _connection.VideoQueueDelay,
                _connection.SentBytes(TrafficClass.Video),
                _time.GetElapsedTime(0)
            )
        )
        {
            case LateVideoStep.Skip:
                return false;
            case LateVideoStep.SkipAndRequestKeyframe:
                LogVideoLate(_logger, _connection.VideoQueueDelay);
                KeyframeWanted?.Invoke(this, EventArgs.Empty);
                return false;
            case LateVideoStep.Replace:
                LogVideoReplaced(_logger, _connection.DiscardQueuedVideo());
                break;
        }

        _connection.NoteMediaFrame(frame.Data.Length);
        return _videoWriter.Write(
            _connection,
            frame.Data,
            frame.Timestamp,
            capture,
            timing,
            orientation: MediaExtensionValues.ToCvo(frame.Orientation),
            keyframe: frame.Keyframe
        );
    }

    /// <summary>Sends an encoded audio packet.</summary>
    /// <param name="frame">The packet.</param>
    /// <param name="capture">When it was captured, on this side's wall clock.</param>
    /// <returns>Whether the connection took it.</returns>
    public bool TrySend(in EncodedAudioFrame frame, NtpTime? capture) =>
        _audioWriter is not null
        && _audioWriter.Write(
            _connection,
            frame.Data,
            frame.Timestamp,
            capture,
            audioLevel: frame.Level is { } level ? MediaExtensionValues.ToAudioLevel(level) : null
        );

    /// <summary>Asks the peer for a keyframe.</summary>
    public void RequestKeyframe() => _videoReceiver?.RequestKeyframe();

    /// <summary>Takes a received packet.</summary>
    /// <param name="packet">The packet.</param>
    public void OnPacket(ReceivedRtpPacket packet)
    {
        RtpHeader header = packet.Header;
        if (header.PayloadType == _videoPayloadType)
        {
            _videoReceiver?.OnPacket(in header, packet.Payload.Span);
        }
        else if (header.PayloadType == _audioPayloadType)
        {
            _audioReceiver?.OnPacket(in header, packet.Payload.Span);
        }
    }

    /// <summary>Takes a sender report of the peer's.</summary>
    /// <param name="report">The report.</param>
    public void OnSenderReport(ReceivedSenderReport report)
    {
        NtpTime ntp = new(report.NtpTimestamp);
        if (report.Ssrc == _videoReceiver?.Ssrc)
        {
            _videoReceiver.OnSenderReport(ntp, report.RtpTimestamp);
        }
        else
        {
            _audioReceiver?.OnSenderReport(report.Ssrc, ntp, report.RtpTimestamp);
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _videoReceiver?.Dispose();

    private static RtpStreamWriter Writer(AgreedTrack track, PlayoutDelayRange? asked = null) =>
        new(
            track.Format.CreatePacketizer(),
            (byte)track.Local.PayloadType,
            track.Section.LocalSsrc,
            new ClockRate(track.Format.ClockRate),
            asked is { } delay ? new PlayoutDelay(delay.Minimum, delay.Maximum) : null
        );

    [LoggerMessage(
        1210,
        LogLevel.Debug,
        "Video waited {Waited} to be sent; it is dropped until the keyframe asked for replaces it."
    )]
    private static partial void LogVideoLate(ILogger logger, TimeSpan waited);

    [LoggerMessage(
        1211,
        LogLevel.Debug,
        "A keyframe replaces {Packets} packets that waited too long."
    )]
    private static partial void LogVideoReplaced(ILogger logger, int packets);
}
