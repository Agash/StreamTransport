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

// A 1 kHz tone pushed in 10 ms chunks from a timer, stereo at 48 kHz unless told otherwise, stamped with
// capture times or, when observed, with times it was only observed at.
internal sealed class ToneSource(int rate = 48_000, int channels = 2, bool observed = false)
    : IAudioSource
{
    public AudioFormat Format { get; } = new(SampleFormat.F32, rate, channels);

    public IDisposable Connect(IAudioFrameConsumer consumer) =>
        new Pusher(consumer, Format, observed);

    private sealed class Pusher : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly DeliveryGate _gate = new();

        public Pusher(IAudioFrameConsumer consumer, AudioFormat format, bool observed) =>
            _ = Task.Run(() => RunAsync(consumer, format, observed, _gate, _stop));

        // The gate closes before this returns; the loop ends on the cancellation by itself.
        public void Dispose()
        {
            _gate.Close();
            _stop.Cancel();
        }

        private static async Task RunAsync(
            IAudioFrameConsumer consumer,
            AudioFormat format,
            bool observed,
            DeliveryGate gate,
            CancellationTokenSource stop
        )
        {
            using CancellationTokenSource owned = stop;
            CancellationToken cancellationToken = stop.Token;
            int samples = format.SampleRate / 100;
            using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(10));
            float[] values = new float[samples * format.Channels];
            MediaTime start = MediaClock.System.Now;
            for (long chunk = 0; await timer.WaitForNextTickAsync(cancellationToken); chunk++)
            {
                for (int s = 0; s < samples; s++)
                {
                    float value =
                        0.5f
                        * MathF.Sin(
                            2
                                * MathF.PI
                                * 1000
                                * (((chunk * samples) + s) / (float)format.SampleRate)
                        );
                    values.AsSpan(s * format.Channels, format.Channels).Fill(value);
                }

                MediaTime at = start + new ClockRate(format.SampleRate).ToTimeSpan(chunk * samples);
                using (gate.Enter(out bool open))
                {
                    if (!open)
                    {
                        return;
                    }

                    consumer.OnFrame(
                        new AudioFrame(
                            unsafe(MemoryMarshal.AsBytes(values.AsSpan())),
                            format,
                            observed ? MediaTimestamp.Observed(at) : MediaTimestamp.Captured(at)
                        )
                    );
                }
            }
        }
    }
}
