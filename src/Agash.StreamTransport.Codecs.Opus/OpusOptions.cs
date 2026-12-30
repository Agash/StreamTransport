using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using LibOpus.Interop;

namespace Agash.StreamTransport.Codecs.Opus;

/// <summary>Settings particular to Opus, beyond an <see cref="AudioEncoderConfiguration"/>.</summary>
public sealed record OpusOptions
{
    /// <summary>The encoder's effort, 0 (fastest) to 10 (best).</summary>
    public int Complexity { get; init; } = 7;
}
