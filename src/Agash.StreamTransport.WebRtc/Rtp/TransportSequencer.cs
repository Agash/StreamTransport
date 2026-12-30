using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Sdp;
using Agash.StreamTransport.WebRtc.Srtp;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// Numbers packets across all streams as they leave, in the header extension transport-wide congestion control
/// feedback reports by: the feedback browsers send where they do not offer RFC 8888.
/// </summary>
internal sealed class TransportSequencer
{
    /// <summary>
    /// The room a packet without an extension block needs for the number: a block header, the element and its
    /// padding.
    /// </summary>
    public const int Room = 8;

    private RtpExtensionMap? _extensions;

    // Read and written only as a packet leaves, which one does at a time.
    private ushort _next = SecureRandom.SequenceNumber();

    /// <summary>Gets a value indicating whether packets are numbered.</summary>
    public bool IsActive => Volatile.Read(ref _extensions) is not null;

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreement">The agreement.</param>
    public void Apply(SessionAgreement agreement) =>
        Volatile.Write(
            ref _extensions,
            agreement.TransportWideFeedback ? agreement.Extensions : null
        );

    /// <summary>Gives a packet the next number, before it is protected.</summary>
    /// <param name="buffer">The packet, with the room after it that it was made with.</param>
    /// <param name="length">The packet's length, which may grow.</param>
    /// <returns>The number; null when the packet carries none.</returns>
    public ushort? Stamp(Span<byte> buffer, ref int length)
    {
        if (Volatile.Read(ref _extensions) is not { } extensions)
        {
            return null;
        }

        Span<byte> room = buffer[
            ..(buffer.Length - SrtpSession.MaxProtectionOverhead - IceAgent.SendTailroom)
        ];
        int stamped = extensions.InsertTransportSequence(room, length, _next);
        if (stamped < 0)
        {
            return null;
        }

        length = stamped;
        return _next++;
    }

    /// <summary>
    /// What the number will add to a packet. It depends on the room left in the packet's extension block, so it is
    /// tried on a copy of the header.
    /// </summary>
    /// <param name="packet">The packet.</param>
    /// <returns>The bytes.</returns>
    public int GrowthOf(ReadOnlySpan<byte> packet)
    {
        if (Volatile.Read(ref _extensions) is not { } extensions)
        {
            return 0;
        }

        int header = RtpPacket.HeaderLength(packet);
        Span<byte> scratch = stackalloc byte[RtpSendHistory.MaximumPacketLength];
        packet[..header].CopyTo(scratch);
        return Math.Max(0, extensions.InsertTransportSequence(scratch, header, 0) - header);
    }
}
