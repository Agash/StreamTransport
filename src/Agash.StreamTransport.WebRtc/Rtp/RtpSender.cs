using System.Buffers;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Congestion;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtcp;
using Agash.StreamTransport.WebRtc.Sdp;
using Agash.StreamTransport.WebRtc.Srtp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// Sends RTP: media is written into a packet and queued at the pacer, and what the pacer lets go is finished,
/// protected in place, accounted for and sent.
/// </summary>
/// <param name="core">What the connection shares.</param>
/// <param name="sections">Each stream's section, for its MID.</param>
/// <param name="departure">Finishes packets as they leave.</param>
/// <param name="breakers">The circuit breakers, which stop media.</param>
/// <param name="sources">Counts packets for sender reports.</param>
/// <param name="marking">DSCP marking.</param>
/// <param name="pathMtu">The largest datagram to send.</param>
/// <param name="congestion">Congestion control; null when nothing controls the rate.</param>
/// <param name="queue">Takes a packet to send.</param>
internal sealed partial class RtpSender(
    ConnectionCore core,
    StreamSections sections,
    RtpDeparture departure,
    StreamBreakers breakers,
    RtpSources sources,
    DiffServMarking marking,
    PathMtuSearches pathMtu,
    CongestionControl? congestion,
    Action<PacedPacket> queue
)
{
    private readonly DtlsSrtpTransport _secure = core.Secure;
    private readonly ILogger _logger = core.Logger;
    private RtpExtensionMap _extensions = RtpExtensionMap.None;

    private long _mediaPackets;
    private volatile bool _paused;
    private long _retransmissions;

    /// <summary>Gets how many media and FEC packets went out.</summary>
    public long MediaPackets => Interlocked.Read(ref _mediaPackets);

    /// <summary>Gets how many retransmissions went out.</summary>
    public long Retransmissions => Interlocked.Read(ref _retransmissions);

    /// <summary>Gets or sets a value indicating whether new media is refused because there is no path to send it over.</summary>
    public bool IsPaused
    {
        get => _paused;
        set => _paused = value;
    }

    private bool HasCeased => breakers.State == CircuitBreakerState.Open;

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreement">The agreement.</param>
    public void Apply(SessionAgreement agreement) =>
        Volatile.Write(ref _extensions, agreement.Extensions);

    /// <summary>Writes a media payload into a packet and queues it. The payload is copied once.</summary>
    /// <param name="payloadType">The payload type.</param>
    /// <param name="ssrc">The SSRC the stream was set up with.</param>
    /// <param name="timestamp">The RTP timestamp.</param>
    /// <param name="marker">The marker bit.</param>
    /// <param name="payload">The payload.</param>
    /// <param name="values">The header extension values, of those agreed.</param>
    /// <returns>False when nothing can be sent.</returns>
    public bool TryQueue(
        byte payloadType,
        uint ssrc,
        uint timestamp,
        bool marker,
        ReadOnlySpan<byte> payload,
        RtpExtensionValues values
    )
    {
        if (_secure.Keys is null || HasCeased || IsPaused)
        {
            return false;
        }

        RtpExtensionMap extensions = Volatile.Read(ref _extensions);

        // Room to protect the packet in place, and around it for a relay's framing.
        byte[] buffer = ArrayPool<byte>.Shared.Rent(
            IceAgent.SendHeadroom
                + IceAgent.SendTailroom
                + RtpPacket.FixedHeaderLength
                + extensions.MaximumBlockLength
                + payload.Length
                + SrtpSession.MaxProtectionOverhead
        );
        int length = RtpPacket.WriteWithTimingOffset(
            buffer.AsSpan(IceAgent.SendHeadroom),
            marker,
            payloadType,
            sequenceNumber: 0, // given as it leaves
            timestamp,
            ssrc,
            payload,
            extensions,
            sections.WithMid(ssrc, values),
            out int timingAt
        );
        queue(
            new PacedPacket(
                buffer,
                length,
                core.Streams.AudioSsrcs.Contains(ssrc) ? TrafficClass.Audio : TrafficClass.Video
            )
            {
                Offset = IceAgent.SendHeadroom,
                ExitMark =
                    timingAt >= 0 && values.AbsoluteCaptureTimeNtp is { } capture
                        ? new PacerExitMark(timingAt + VideoTiming.PacerExitOffset, capture)
                        : null,
            }
        );
        return true;
    }

    /// <summary>
    /// Sends a packet the pacer lets go. The pacer runs one send at a time in queue order, so SRTP protection is
    /// never concurrent.
    /// </summary>
    /// <param name="packet">The packet.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>Whether it went out.</returns>
    public ValueTask<bool> TransmitAsync(PacedPacket packet, CancellationToken cancellationToken)
    {
        if (
            core.Ice.Agent is not { } agent
            || !TryFinish(
                packet,
                out RtpHeader header,
                out int payloadLength,
                out int length,
                out ushort? transportSequence
            )
        )
        {
            if (packet.Class == TrafficClass.Probe)
            {
                pathMtu.OnProbeAbandoned();
            }

            return ValueTask.FromResult(false);
        }

        Count(packet.Class, header, payloadLength);
        if (
            core.Options.RepairOverStandby
            && packet.Class is TrafficClass.Retransmission or TrafficClass.Repair
            && agent.HasStandby
        )
        {
            return SendOnStandbyAsync(agent, packet, length, cancellationToken);
        }

        EcnCodepoint ecn = congestion?.OnSent(
            header.Ssrc,
            header.SequenceNumber,
            transportSequence,
            length,
            packet.Class
        ) ?? EcnCodepoint.NotEct;

        // Probes are meant to be lost (RFC 8899 section 3); they are not media a breaker watches.
        if (packet.Class != TrafficClass.Probe)
        {
            breakers.OnSent(header.Ssrc, header.SequenceNumber, length);
        }

        return SendAsync(agent, packet, length, marking.For(packet.Class, ecn), cancellationToken);
    }

    private static async ValueTask<bool> SendAsync(
        IceAgent agent,
        PacedPacket packet,
        int length,
        IpMarking marking,
        CancellationToken cancellationToken
    )
    {
        await agent
            .SendInPlaceAsync(packet.Buffer, packet.Offset, length, marking, cancellationToken)
            .ConfigureAwait(false);
        return true;
    }

    [LoggerMessage(
        EventId = 1176,
        Level = LogLevel.Warning,
        Message = "RTP sequence {Sequence} on SSRC {Ssrc} reached the wire out of order; it is dropped, as protecting it would reuse an SRTP index"
    )]
    private static partial void LogOutOfOrder(ILogger logger, uint ssrc, ushort sequence);

    [LoggerMessage(
        EventId = 1182,
        Level = LogLevel.Debug,
        Message = "Dropped a {Bytes}-byte {Class} datagram: the path takes up to {Limit} bytes"
    )]
    private static partial void LogAbovePathMtu(
        ILogger logger,
        int bytes,
        TrafficClass @class,
        int limit
    );

    // The packet as it goes on the wire, protected in place.
    private bool TryFinish(
        PacedPacket packet,
        out RtpHeader header,
        out int payloadLength,
        out int length,
        out ushort? transportSequence
    )
    {
        payloadLength = 0;
        length = 0;
        transportSequence = null;
        header = default;
        if (
            _secure.Keys is not { } keys
            || HasCeased
            || !RtpPacket.TryParse(packet.Packet.Span, out header, out ReadOnlySpan<byte> payload)
        )
        {
            return false;
        }

        payloadLength = payload.Length;
        int finished = departure.Finish(packet, ref header, payload, out transportSequence);
        if (!keys.TryProtectRtp(packet.Buffer.AsSpan(packet.Offset), finished, out length))
        {
            LogOutOfOrder(_logger, header.Ssrc, header.SequenceNumber);
            return false;
        }

        // New packets keep to the confirmed size. Media already cut for a larger one, and repairs of it, goes as a
        // probe with application data (RFC 8899 section 4.1), unless this path has refused that size.
        int limit = pathMtu.LargestUnrefusedSize;
        if (packet.Class != TrafficClass.Probe && length > limit)
        {
            LogAbovePathMtu(_logger, length, packet.Class, limit);
            return false;
        }

        return true;
    }

    private void Count(TrafficClass traffic, in RtpHeader header, int payloadLength)
    {
        sources.OnSent(header, payloadLength, core.Clock.Micros);
        if (traffic == TrafficClass.Retransmission)
        {
            _ = Interlocked.Increment(ref _retransmissions);
            core.Metrics.Retransmissions.Add(1, WebRtcMetrics.Direction("sent"));
        }
        else if (traffic != TrafficClass.Probe)
        {
            _ = Interlocked.Increment(ref _mediaPackets);
            core.Metrics.PacketsSent.Add(1);
        }
    }

    // A repair on the standby path: kept out of the media path's congestion control and feedback, and sent on the
    // media path after all if the standby went away.
    private async ValueTask<bool> SendOnStandbyAsync(
        IceAgent agent,
        PacedPacket packet,
        int length,
        CancellationToken cancellationToken
    )
    {
        core.Metrics.StandbyRepairs.Add(1);
        IpMarking repair = marking.For(TrafficClass.Repair, EcnCodepoint.NotEct);
        return await agent
                .TrySendOnStandbyAsync(
                    packet.Buffer,
                    packet.Offset,
                    length,
                    repair,
                    cancellationToken
                )
                .ConfigureAwait(false)
            || await SendAsync(agent, packet, length, repair, cancellationToken)
                .ConfigureAwait(false);
    }
}
