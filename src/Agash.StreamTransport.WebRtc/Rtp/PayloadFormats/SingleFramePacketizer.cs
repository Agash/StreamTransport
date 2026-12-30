using System.Globalization;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>Packetizes a format whose frames each travel whole in one RTP payload.</summary>
internal sealed class SingleFramePacketizer : IRtpPacketizer
{
    /// <inheritdoc/>
    /// <exception cref="ArgumentException">The frame is larger than a payload may be.</exception>
    public void Packetize(ReadOnlySpan<byte> frame, int maxPayloadSize, RtpPayloadWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (frame.Length > maxPayloadSize)
        {
            throw new ArgumentException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The frame is {frame.Length} bytes; a payload holds at most {maxPayloadSize}."
                ),
                nameof(frame)
            );
        }

        writer.Reset();
        frame.CopyTo(writer.Add(frame.Length));
    }
}
