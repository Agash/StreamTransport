using System.Collections.Immutable;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Codecs.FFmpeg;
using Agash.StreamTransport.Codecs.Opus;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Tests;

// A moving gradient pushed at a steady rate from a timer, in the first CPU format the consumer takes,
// in the orientation given (a camera mounted sideways).
internal sealed class GradientSource(TimeSpan interval, VideoOrientation orientation = default)
    : IVideoSource
{
    public const int Width = 320;
    public const int Height = 240;

    public static VideoSize Size => new(Width, Height);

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

    public IDisposable Connect(IVideoFrameConsumer consumer, VideoConstraints constraints)
    {
        PixelFormat format = constraints.PixelFormats.FirstOrDefault(static f =>
            f is PixelFormat.Nv12 or PixelFormat.I420
        );
        if (format is not (PixelFormat.Nv12 or PixelFormat.I420))
        {
            format = PixelFormat.I420;
        }

        return new Pusher(consumer, format, interval, orientation);
    }

    private sealed class Pusher : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly DeliveryGate _gate = new();

        public Pusher(
            IVideoFrameConsumer consumer,
            PixelFormat format,
            TimeSpan interval,
            VideoOrientation orientation
        ) => _ = Task.Run(() => RunAsync(consumer, format, interval, orientation, _gate, _stop));

        // The gate closes before this returns; the loop ends on the cancellation by itself.
        public void Dispose()
        {
            _gate.Close();
            _stop.Cancel();
        }

        private static async Task RunAsync(
            IVideoFrameConsumer consumer,
            PixelFormat format,
            TimeSpan interval,
            VideoOrientation orientation,
            DeliveryGate gate,
            CancellationTokenSource stop
        )
        {
            using CancellationTokenSource owned = stop;
            CancellationToken cancellationToken = stop.Token;
            using PeriodicTimer timer = new(interval);
            byte[] pixels = new byte[PlaneLayout.PackedSize(format, Size)];
            for (int index = 0; await timer.WaitForNextTickAsync(cancellationToken); index++)
            {
                for (int y = 0; y < Height; y++)
                {
                    for (int x = 0; x < Width; x++)
                    {
                        pixels[(y * Width) + x] = Luma(index, x, y);
                    }
                }

                pixels.AsSpan(Width * Height).Fill(128);
                using (gate.Enter(out bool open))
                {
                    if (!open)
                    {
                        return;
                    }

                    consumer.OnFrame(
                        new VideoFrame(
                            new CpuImage(PlaneLayout.Packed(format, Size)),
                            new VideoFormat(format, Width, Height),
                            MediaTimestamp.Captured(MediaClock.System.Now),
                            pixels,
                            VideoColor.Bt709,
                            orientation
                        )
                    );
                }
            }
        }
    }
}
