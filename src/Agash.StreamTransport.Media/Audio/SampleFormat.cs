using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>The sample type of interleaved PCM.</summary>
public enum SampleFormat
{
    /// <summary>16-bit signed integers.</summary>
    S16,

    /// <summary>32-bit IEEE floats in [-1, 1].</summary>
    F32,
}
