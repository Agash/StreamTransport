using System.Buffers;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Srtp;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// Protects this side's video with FlexFEC (RFC 8627): a repair packet per group of its packets, on its own SSRC
/// behind the group. The recovery plan sets the group size.
/// </summary>
/// <param name="options">The longest group.</param>
/// <param name="clock">The connection's clock.</param>
/// <param name="streams">This side's streams.</param>
/// <param name="metrics">The metrics.</param>
internal sealed class FecProtector(
    RecoveryPolicyOptions options,
    ConnectionClock clock,
    LocalStreams streams,
    WebRtcMetrics metrics
)
{
    private readonly int _longestGroup = Math.Clamp(
        options.MaximumGroupSize,
        1,
        FlexFec.MaxProtected
    );
    private readonly Lock _gate = new();
    private readonly FlexFecAccumulator _parity = new();
    private FecSender? _agreed;

    // 0 sends no repairs: off until loss is seen.
    private int _groupSize;
    private long _packets;
    private long _frames;

    /// <summary>Gets a value indicating whether an exchange agreed on it.</summary>
    public bool IsActive => Volatile.Read(ref _agreed) is not null;

    /// <summary>Gets the repair window the peer agreed to; null without an agreement.</summary>
    public TimeSpan? Window => Volatile.Read(ref _agreed)?.Window;

    /// <summary>
    /// Gets what a repair adds to the largest packet it protects: its CSRC and the FEC header for the longest group
    /// the plan may ask for, whose packets are consecutive.
    /// </summary>
    public int RepairOverhead => FlexFec.CsrcLength + FlexFec.HeaderLength(_longestGroup);

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreed">The agreement; null for none.</param>
    public void Apply(FecSender? agreed) => Volatile.Write(ref _agreed, agreed);

    /// <summary>Sets how many packets a repair covers.</summary>
    /// <param name="size">The number; 0 sends no repairs.</param>
    /// <returns>Whether that changed it.</returns>
    public bool SetGroupSize(int size) => Interlocked.Exchange(ref _groupSize, size) != size;

    /// <summary>The packets and frames sent under protection since the last call.</summary>
    /// <returns>The counts.</returns>
    public (long Packets, long Frames) TakeCounts() =>
        (Interlocked.Exchange(ref _packets, 0), Interlocked.Exchange(ref _frames, 0));

    /// <summary>
    /// Folds a packet into its group's parity as it leaves: the parity covers everything after the fixed header,
    /// extensions included (RFC 8627 section 4.2.2), so it is taken with every stamp in it.
    /// </summary>
    /// <param name="ssrc">The SSRC the packet's stream was set up with.</param>
    /// <param name="packet">The packet, before SRTP.</param>
    /// <returns>The repair to send when it completes a group.</returns>
    public PacedPacket? OnLeaving(uint ssrc, ReadOnlySpan<byte> packet)
    {
        if (Volatile.Read(ref _agreed) is not { } agreed || agreed.ProtectedSsrc != ssrc)
        {
            return null;
        }

        _ = Interlocked.Increment(ref _packets);
        if ((packet[1] & 0x80) != 0)
        {
            _ = Interlocked.Increment(ref _frames);
        }

        int group = Volatile.Read(ref _groupSize);
        lock (_gate)
        {
            if (group <= 0)
            {
                _parity.Reset();
                return null;
            }

            _parity.Add(packet, clock.Now, agreed.Window);
            return _parity.TryComplete(Math.Min(group, _longestGroup), out ReadOnlySpan<byte> body)
                ? Repair(agreed, body)
                : null;
        }
    }

    // The repair, written straight from the parity into a pooled buffer.
    private PacedPacket Repair(FecSender agreed, ReadOnlySpan<byte> body)
    {
        byte[] repair = ArrayPool<byte>.Shared.Rent(
            IceAgent.SendHeadroom
                + IceAgent.SendTailroom
                + RtpPacket.FixedHeaderLength
                + FlexFec.CsrcLength
                + body.Length
                + TransportSequencer.Room
                + SrtpSession.MaxProtectionOverhead
        );
        int length = FlexFec.WriteRepairPacket(
            repair.AsSpan(IceAgent.SendHeadroom),
            agreed.PayloadType,
            0, // given as it leaves
            _parity.LatestTimestamp,
            agreed.FecSsrc,
            streams.WireSsrc(agreed.ProtectedSsrc),
            body
        );
        metrics.FecPackets.Add(1, WebRtcMetrics.Direction("sent"));
        return new PacedPacket(repair, length, TrafficClass.Repair)
        {
            Offset = IceAgent.SendHeadroom,
        };
    }
}
