using System.Collections.Immutable;
using Dtls.Core;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>A negotiated codec in an <c>m=</c> section (<c>a=rtpmap</c> / <c>a=fmtp</c> / <c>a=rtcp-fb</c>).</summary>
/// <param name="PayloadType">The RTP payload type.</param>
/// <param name="EncodingName">The encoding name, e.g. <c>opus</c>, <c>H264</c>, <c>H265</c>.</param>
/// <param name="ClockRate">The RTP clock rate in Hz.</param>
/// <param name="Channels">The channel count (audio only), or null.</param>
/// <param name="FormatParameters">The <c>a=fmtp</c> parameter string, or null.</param>
/// <param name="RtcpFeedback">The <c>a=rtcp-fb</c> values advertised for this codec (e.g. <c>nack</c>, <c>nack pli</c>).</param>
public readonly record struct SdpCodec(
    int PayloadType,
    string EncodingName,
    int ClockRate,
    int? Channels,
    string? FormatParameters,
    ImmutableArray<string> RtcpFeedback
);
