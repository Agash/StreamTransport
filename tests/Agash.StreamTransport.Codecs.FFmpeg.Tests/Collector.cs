using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg.Tests;

// Keeps every access unit an encoder hands out.
internal sealed class Collector : IEncodedVideoConsumer
{
    public List<(byte[] Data, bool Keyframe, MediaTimestamp Timestamp)> Units { get; } = [];

    public void OnEncoded(in EncodedVideoFrame frame) =>
        Units.Add((frame.Data.ToArray(), frame.Keyframe, frame.Timestamp));

    public long Bytes(int from, int to) =>
        Units.Skip(from).Take(to - from).Sum(static unit => (long)unit.Data.Length);
}
