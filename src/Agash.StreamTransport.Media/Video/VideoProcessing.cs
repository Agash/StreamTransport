namespace Agash.StreamTransport.Media;

/// <summary>What a processor turns frames into.</summary>
/// <param name="Output">What the next stage accepts: storages, pixel formats and GPU.</param>
/// <param name="Size">The size to scale to; null keeps the input size (doubled in width when packing alpha).</param>
/// <param name="Color">
/// The colour to convert to; null keeps the input's. Processors convert the YCbCr matrix and range;
/// primaries and transfer are carried as stated and not converted, so a source in other primaries or an
/// HDR transfer is mapped before it reaches one. The GPU processors make 4:2:0 chroma as the average of
/// each 2x2 block, centre-sited.
/// </param>
/// <param name="Alpha">What to do with transparency.</param>
public sealed record VideoProcessing(
    VideoConstraints Output,
    VideoSize? Size = null,
    VideoColor? Color = null,
    AlphaLayout Alpha = AlphaLayout.None
);
