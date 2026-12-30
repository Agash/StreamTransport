using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// The playout delay a sender asks of the receiver, from capture to render: zero for both asks to render
/// as soon as possible. Carried in 10 ms units of 12 bits each, so at most 40.95 s.
/// </summary>
/// <param name="Minimum">The least delay.</param>
/// <param name="Maximum">The most delay.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct PlayoutDelay(TimeSpan Minimum, TimeSpan Maximum)
{
    /// <summary>The extension's length on the wire.</summary>
    public const int Length = 3;

    private static readonly TimeSpan _unit = TimeSpan.FromMilliseconds(10);

    internal static PlayoutDelay? Read(ReadOnlySpan<byte> value)
    {
        if (value.Length != Length)
        {
            return null;
        }

        uint raw = ((uint)value[0] << 16) | ((uint)value[1] << 8) | value[2];
        return new PlayoutDelay(_unit * (raw >> 12), _unit * (raw & 0xFFF));
    }

    internal void Write(Span<byte> value)
    {
        uint raw = (Units(Minimum) << 12) | Units(Maximum);
        value[0] = (byte)(raw >> 16);
        value[1] = (byte)(raw >> 8);
        value[2] = (byte)raw;
    }

    private static uint Units(TimeSpan delay) => (uint)Math.Clamp(delay / _unit, 0, 0xFFF);
}
