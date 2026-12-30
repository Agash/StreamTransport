using System.Buffers;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>What to do with one frame beyond encoding it.</summary>
/// <param name="Keyframe">Make it a keyframe (an IDR), as for a new receiver or loss recovery.</param>
public readonly record struct EncodeRequest(bool Keyframe = false);
