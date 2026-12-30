using System.Buffers;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Rtp;

namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>
/// Received audio: each packet copied out of the receive buffer, numbered, placed on the stream's timeline and stamped
/// with its capture time. Runs on the connection's receive thread.
/// </summary>
/// <param name="rate">The stream's RTP clock rate.</param>
/// <param name="connection">The connection.</param>
/// <param name="consumer">Takes the packets.</param>
internal sealed class AudioReceiver(
    ClockRate rate,
    PeerConnection connection,
    IReceivedMediaConsumer consumer
)
{
    private readonly RtpClockAligner _aligner = new(rate);
    private bool _captureTimes;
    private uint _ssrc;
    private long _sequence = -1;
    private long _position = -1;
    private uint _lastTimestamp;

    /// <summary>Takes a packet.</summary>
    /// <param name="header">Its header.</param>
    /// <param name="payload">Its payload, copied out of the receive buffer.</param>
    public void OnPacket(in RtpHeader header, ReadOnlySpan<byte> payload)
    {
        _ssrc = header.Ssrc;
        if (header.AbsoluteCaptureTimeNtp is { } ntp and not 0)
        {
            _captureTimes = true;
            _aligner.Record(new NtpTime(ntp), header.Timestamp);
        }

        // Extended, so the stream's numbering and timeline never wrap.
        _sequence =
            _sequence < 0
                ? header.SequenceNumber
                : _sequence + (short)(ushort)(header.SequenceNumber - (ushort)_sequence);
        long position = _position < 0 ? 0 : _position + (int)(header.Timestamp - _lastTimestamp);
        if (_position < 0 || position > _position)
        {
            _position = position;
            _lastTimestamp = header.Timestamp;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Max(payload.Length, 1));
        payload.CopyTo(buffer);
        NtpTime? capture = _aligner.TryGetCapture(header.Timestamp, out NtpTime at) ? at : null;
        consumer.OnAudioPacket(
            new EncodedFrameBuffer(buffer, payload.Length),
            _sequence,
            rate.ToTimeSpan(position),
            capture,
            header.Extensions.AudioLevel is { } level
                ? MediaExtensionValues.FromAudioLevel(
                    level,
                    connection.Agreement.PeerSignalsVoiceActivity
                )
                : null
        );
    }

    /// <summary>
    /// Takes a sender report, the capture-time anchor when the packets carry no abs-capture-time.
    /// </summary>
    /// <param name="ssrc">The source it is about.</param>
    /// <param name="ntp">The report's wall clock time.</param>
    /// <param name="rtpTimestamp">The RTP timestamp that corresponds to it.</param>
    public void OnSenderReport(uint ssrc, NtpTime ntp, uint rtpTimestamp)
    {
        if (!_captureTimes && ssrc == _ssrc)
        {
            _aligner.Record(ntp, rtpTimestamp);
        }
    }
}
