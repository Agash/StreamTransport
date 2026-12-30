using System.Buffers;
using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>What an RTP payload carries that frame assembly and decoder start-up care about.</summary>
[Flags]
public enum RtpPayloadTraits
{
    /// <summary>Nothing of note.</summary>
    None = 0,

    /// <summary>
    /// The payload opens a coded sequence, where a receiver that lost its place can start again: an H.265
    /// VPS, an H.264 SPS, or an AV1 packet with the N bit.
    /// </summary>
    SequenceStart = 1 << 0,

    /// <summary>Part of a picture a decoder can start from: an H.265 IRAP, an H.264 IDR, an AV1 key frame.</summary>
    Keyframe = 1 << 1,

    /// <summary>An H.265 video parameter set.</summary>
    VideoParameters = 1 << 2,

    /// <summary>An H.264 or H.265 sequence parameter set, or an AV1 sequence header.</summary>
    SequenceParameters = 1 << 3,

    /// <summary>An H.264 or H.265 picture parameter set.</summary>
    PictureParameters = 1 << 4,
}
