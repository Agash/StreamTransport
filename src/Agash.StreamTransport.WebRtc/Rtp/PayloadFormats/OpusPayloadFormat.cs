using System.Buffers;
using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>
/// The Opus RTP payload format (RFC 7587): each Opus packet is one RTP payload, at a 48 kHz RTP clock
/// whatever the audio's sample rate, offered as stereo with in-band forward error correction.
/// </summary>
public sealed class OpusPayloadFormat : RtpPayloadFormat
{
    private OpusPayloadFormat() { }

    /// <summary>The format.</summary>
    public static OpusPayloadFormat Instance { get; } = new();

    /// <inheritdoc/>
    public override string EncodingName => "opus";

    /// <inheritdoc/>
    public override SdpMediaKind Kind => SdpMediaKind.Audio;

    /// <inheritdoc/>
    public override int ClockRate => 48_000;

    /// <inheritdoc/>
    public override int? Channels => 2;

    /// <inheritdoc/>
    public override ImmutableArray<string?> FormatParameterSets => ["minptime=10;useinbandfec=1"];

    /// <inheritdoc/>
    public override IRtpPacketizer CreatePacketizer() => new SingleFramePacketizer();

    /// <inheritdoc/>
    public override IRtpDepacketizer CreateDepacketizer() => new SingleFrameDepacketizer();
}
