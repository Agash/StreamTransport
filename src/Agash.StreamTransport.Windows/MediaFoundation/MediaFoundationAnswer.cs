using System.Runtime.InteropServices;
using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.MediaFoundation;

/// <summary>What a reader answers a request for a sample with.</summary>
/// <param name="Status">Whether there is one.</param>
/// <param name="Flags">What changed on the stream.</param>
/// <param name="Time">The sample's time, in 100 ns units.</param>
/// <param name="Sample">The sample, borrowed; none for a stream tick or a format change.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct MediaFoundationAnswer(
    HResult Status,
    MF_SOURCE_READER_FLAG Flags,
    long Time,
    ComPtr<IMFSample> Sample
);
