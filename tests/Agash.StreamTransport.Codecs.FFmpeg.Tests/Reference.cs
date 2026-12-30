using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg.Tests;

// Decodes access units with FFmpeg's software decoder for the codec, independent of the encoder.
internal static class Reference
{
    public static List<(int Width, int Height, double MeanLuma)> Decode(
        VideoCodecId codec,
        IEnumerable<byte[]> units
    )
    {
        string name =
            codec == VideoCodecId.H264 ? "h264"
            : codec == VideoCodecId.H265 ? "hevc"
            : "libdav1d";
        List<(int, int, double)> frames = [];
        using var decoder = FF.Decoder.Create(FF.Codec.FindDecoder(name));
        using FF.Packet packet = new();
        using FF.Frame yuv = new();
        using FF.Scaler scaler = new();
        void Collect(FF.Frame frame)
        {
            yuv.Width = frame.Width;
            yuv.Height = frame.Height;
            yuv.PixelFormat = FF.PixelFormat.Yuv420P;
            scaler.Scale(frame, yuv);
            FF.ReadOnlyImagePlane luma = yuv.GetPlane(0);
            long sum = 0;
            for (int row = 0; row < luma.Height; row++)
            {
                foreach (byte value in luma.GetRow(row))
                {
                    sum += value;
                }
            }

            frames.Add((frame.Width, frame.Height, sum / (double)(luma.Height * luma.RowLength)));
        }

        foreach (byte[] unit in units)
        {
            packet.CopyFrom(unit);
            foreach (FF.Frame frame in decoder.Decode(packet))
            {
                Collect(frame);
            }
        }

        foreach (FF.Frame frame in decoder.Drain())
        {
            Collect(frame);
        }

        return frames;
    }
}
