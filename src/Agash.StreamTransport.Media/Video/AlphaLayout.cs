namespace Agash.StreamTransport.Media;

/// <summary>How transparency travels through an opaque codec.</summary>
public enum AlphaLayout
{
    /// <summary>No alpha: the frames are opaque, or alpha is dropped.</summary>
    None,

    /// <summary>
    /// Colour and alpha side by side in one opaque frame twice as wide: colour on the left, alpha as luma
    /// on the right with neutral chroma, in the frame's range (16-235 limited, 0-255 full). The colour
    /// width and height are even, so no 4:2:0 chroma block spans both halves. A processor packs frames
    /// with alpha into it before an encoder; any codec carries it.
    /// </summary>
    PackSideBySide,

    /// <summary>The reverse of <see cref="PackSideBySide"/>: an opaque side-by-side frame back to one with alpha.</summary>
    UnpackSideBySide,

    /// <summary>
    /// Colour and alpha stacked in one opaque frame twice as tall: colour on top, alpha as luma below
    /// with neutral chroma, as in <see cref="PackSideBySide"/>. For a picture whose doubled width an
    /// encoder cannot take (H.264's 4096 columns on every hardware encoder) while its doubled height
    /// fits: 1440p alpha in H.264 is 2560x2880.
    /// </summary>
    PackStacked,

    /// <summary>The reverse of <see cref="PackStacked"/>: an opaque stacked frame back to one with alpha.</summary>
    UnpackStacked,

    /// <summary>
    /// Alpha as the codec's own auxiliary picture layer, in the same access unit and RTP stream as the
    /// colour, which stays the base layer a decoder that ignores the layer shows opaque. H.265 has it
    /// (AUX_ALPHA with the alpha channel information SEI, RFC 7798 carries both layers); VVC (AUX_ALPHA,
    /// H.274 alpha information, RFC 9328) and AV2 define it the same way. Negotiated only where both the
    /// encoder and the decoder in use code the layer.
    /// </summary>
    Layer,
}
