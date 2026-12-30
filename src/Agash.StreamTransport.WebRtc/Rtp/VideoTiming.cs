using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// Sender timing of one video frame, as the video-timing extension carries it on the frame's last packet:
/// milliseconds after capture at which encoding started and finished, packetization finished and the last
/// packet left the pacer, and two slots a relay on the path may stamp. Each saturates at 65535 ms.
/// </summary>
/// <param name="Flags">Why the frame is timed: <see cref="ByTimer"/>, <see cref="BySize"/>, or both.</param>
/// <param name="EncodeStart">When encoding started.</param>
/// <param name="EncodeFinish">When encoding finished.</param>
/// <param name="PacketizationFinish">When the frame's packets went to the pacer.</param>
/// <param name="PacerExit">When the frame's last packet left the pacer.</param>
/// <param name="Network">A relay's stamp.</param>
/// <param name="Network2">A second relay's stamp.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct VideoTiming(
    byte Flags,
    ushort EncodeStart,
    ushort EncodeFinish,
    ushort PacketizationFinish,
    ushort PacerExit,
    ushort Network,
    ushort Network2
)
{
    /// <summary>The frame is timed because the periodic timer chose it.</summary>
    public const byte ByTimer = 0x01;

    /// <summary>The frame is timed because it was larger than usual.</summary>
    public const byte BySize = 0x02;

    /// <summary>The extension's length on the wire.</summary>
    public const int Length = 13;

    /// <summary>Where <see cref="PacerExit"/> sits in the value, for the pacer to stamp it in place.</summary>
    public const int PacerExitOffset = 7;

    /// <summary>A delta from capture in whole milliseconds, saturated to the field.</summary>
    /// <param name="sinceCapture">The time since capture.</param>
    /// <returns>The field value.</returns>
    public static ushort Delta(TimeSpan sinceCapture) =>
        (ushort)Math.Clamp((long)sinceCapture.TotalMilliseconds, 0, ushort.MaxValue);

    internal static VideoTiming? Read(ReadOnlySpan<byte> value) =>
        value.Length == Length
            ? new VideoTiming(
                value[0],
                BinaryPrimitives.ReadUInt16BigEndian(value[1..]),
                BinaryPrimitives.ReadUInt16BigEndian(value[3..]),
                BinaryPrimitives.ReadUInt16BigEndian(value[5..]),
                BinaryPrimitives.ReadUInt16BigEndian(value[7..]),
                BinaryPrimitives.ReadUInt16BigEndian(value[9..]),
                BinaryPrimitives.ReadUInt16BigEndian(value[11..])
            )
            : null;

    internal void Write(Span<byte> value)
    {
        value[0] = Flags;
        BinaryPrimitives.WriteUInt16BigEndian(value[1..], EncodeStart);
        BinaryPrimitives.WriteUInt16BigEndian(value[3..], EncodeFinish);
        BinaryPrimitives.WriteUInt16BigEndian(value[5..], PacketizationFinish);
        BinaryPrimitives.WriteUInt16BigEndian(value[7..], PacerExit);
        BinaryPrimitives.WriteUInt16BigEndian(value[9..], Network);
        BinaryPrimitives.WriteUInt16BigEndian(value[11..], Network2);
    }
}
