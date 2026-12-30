using System.Runtime.InteropServices;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtp;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>
/// Asks for the peer's lost packets, modelled on libwebrtc's <c>NackRequester</c>: a generic NACK (RFC 4585 section
/// 6.2.1) the instant a gap appears, again for what is still missing after a round trip, and a keyframe request once
/// too much is missing or a packet was asked for too often.
/// </summary>
/// <param name="clock">The connection's clock.</param>
/// <param name="ice">The path, whose round trip spaces the requests.</param>
/// <param name="channel">Sends the requests.</param>
/// <param name="sections">Each stream's section.</param>
/// <param name="keyframes">Asks for keyframes.</param>
/// <param name="metrics">The metrics.</param>
internal sealed class NackRequester(
    ConnectionClock clock,
    IceSession ice,
    RtcpChannel channel,
    StreamSections sections,
    KeyframeRequests keyframes,
    WebRtcMetrics metrics
)
{
    // The least time between two requests for the same packet (kUpdateInterval).
    private static readonly TimeSpan _minimumInterval = TimeSpan.FromMilliseconds(20);

    private readonly Lock _gate = new();
    private readonly Dictionary<uint, MissingPackets> _streams = [];
    private readonly List<ushort> _due = [];
    private long _requested;

    /// <summary>Gets how many packets were asked for, repeats included.</summary>
    public long Requested => Interlocked.Read(ref _requested);

    /// <summary>Notes a packet of a stream whose losses can be asked for.</summary>
    /// <param name="ssrc">The stream.</param>
    /// <param name="sequence">The packet's sequence number.</param>
    public void OnReceived(uint ssrc, ushort sequence)
    {
        lock (_gate)
        {
            ref MissingPackets? stream = ref CollectionsMarshal.GetValueRefOrAddDefault(
                _streams,
                ssrc,
                out _
            );
            stream ??= new MissingPackets();
            _due.Clear();
            stream.OnReceived(sequence, clock.Micros, _due, out bool keyframe);
            Ask(ssrc, keyframe);
        }
    }

    /// <summary>Asks again for what is still missing.</summary>
    public void OnTick()
    {
        TimeSpan interval = ice.RepairRoundTrip;
        if (interval < _minimumInterval)
        {
            interval = _minimumInterval;
        }

        lock (_gate)
        {
            foreach ((uint ssrc, MissingPackets stream) in _streams)
            {
                _due.Clear();
                stream.GetDueResends(
                    clock.Micros,
                    interval.Ticks / TimeSpan.TicksPerMicrosecond,
                    _due,
                    out bool keyframe
                );
                Ask(ssrc, keyframe);
            }
        }
    }

    /// <summary>
    /// Stops asking for a stream's packets up to a sequence number, because a complete frame ends there and nothing
    /// before it is of use any more (libwebrtc's <c>NackRequester::ClearUpTo</c>).
    /// </summary>
    /// <param name="ssrc">The stream.</param>
    /// <param name="sequence">The frame's last sequence number.</param>
    public void ForgetUpTo(uint ssrc, ushort sequence)
    {
        lock (_gate)
        {
            if (_streams.TryGetValue(ssrc, out MissingPackets? stream))
            {
                stream.ClearUpTo(sequence);
            }
        }
    }

    // Under the lock, which the due packets are listed under.
    private void Ask(uint ssrc, bool keyframe)
    {
        if (_due.Count > 0)
        {
            OutgoingRtcp packet = channel.BeginFeedback(12 + (_due.Count * 4));
            packet.Advance(
                RtcpFeedback.BuildNack(
                    packet.Free,
                    sections.FeedbackSource(ssrc),
                    ssrc,
                    CollectionsMarshal.AsSpan(_due)
                )
            );
            _ = Interlocked.Add(ref _requested, _due.Count);
            metrics.NackedSequences.Add(_due.Count);
            _ = channel.SendAsync(packet, "NACK", CancellationToken.None);
        }

        if (keyframe)
        {
            _ = keyframes.AskAsync(ssrc, CancellationToken.None);
        }
    }
}
