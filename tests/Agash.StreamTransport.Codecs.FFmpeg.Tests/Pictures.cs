using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg.Tests;

// Synthetic pictures whose content moves every frame, and the means to check what an encoder made.
internal static class Pictures
{
    public const int Width = 320;
    public const int Height = 240;

    public static VideoSize Size => new(Width, Height);

    // A diagonal gradient that slides by a few pixels per frame, with 4:2:0 chroma in NV12 or I420.
    public static byte[] Make(PixelFormat format, int index)
    {
        byte[] pixels = new byte[PlaneLayout.PackedSize(format, Size)];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                pixels[(y * Width) + x] = Luma(index, x, y);
            }
        }

        pixels.AsSpan(Width * Height).Fill(128);
        return pixels;
    }

    public static byte Luma(int index, int x, int y) => (byte)(32 + ((x + y + (index * 3)) % 192));

    public static double MeanLuma(int index)
    {
        long sum = 0;
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                sum += Luma(index, x, y);
            }
        }

        return sum / (double)(Width * Height);
    }

    public static MediaTimestamp Timestamp(int index) =>
        MediaTimestamp.Captured(new MediaTime(1_000_000_000L + (index * 33_333_333L)));

    public static VideoFrame CpuFrame(PixelFormat format, byte[] pixels, int index) =>
        new(
            new CpuImage(PlaneLayout.Packed(format, Size)),
            new VideoFormat(format, Width, Height),
            Timestamp(index),
            pixels
        );
}
