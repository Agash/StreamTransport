using System.Globalization;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Audio;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Wasapi;

namespace Agash.StreamTransport.Windows.Tests;

[TestClass]
[OSCondition(OperatingSystems.Windows)]
public sealed class WasapiTests
{
    public TestContext TestContext { get; set; }

    [TestMethod]
    public void Ring_ReadsInOrderAndDropsTheOldestWhenFull()
    {
        FloatRing ring = new(4);
        ring.Write([1, 2, 3]);
        ring.Write([4, 5]);

        float[] read = new float[6];
        Assert.AreEqual(4, ring.Read(read));
        Assert.AreSequenceEqual([2, 3, 4, 5, 0, 0], read);
        Assert.AreEqual(0, ring.Read(read));

        ring.Write([6, 7, 8, 9, 10]);
        Assert.AreEqual(4, ring.Read(read));
        Assert.AreSequenceEqual([7, 8, 9, 10], read[..4]);
    }

    // Plays a quiet tone on the default output for a moment and hears it back through loopback, at the
    // level the output's volume leaves it. A muted output is unmuted for the test and muted again after.
    [TestMethod]
    [TestCategory("Integration")]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task SinkToLoopbackSource_CarriesTheToneWithCaptureTimes()
    {
        using WasapiAudioSink sink = new();
        TimeSpan latency = default;
        COMException? missing = null;
        try
        {
            await sink.Started.WaitAsync(
                TimeSpan.FromSeconds(5),
                TimeProvider.System,
                TestContext.CancellationToken
            );
            // ! The test fails here when there is none.
            latency = sink.OutputLatency!.Value;
        }
        catch (COMException exception)
        {
            missing = exception;
        }

        if (missing is not null)
        {
            Assert.Inconclusive($"No audio output: {missing.Message}");
        }

        Assert.IsTrue(
            latency > TimeSpan.Zero && latency < TimeSpan.FromSeconds(1),
            $"Latency {latency}."
        );
        using var volume = DefaultOutputVolume.Unmuted();
        using WasapiAudioSource source = new(WasapiEndpoint.DefaultOutputLoopback);
        Heard heard = new(samples: 48_000 / 4);
        using IDisposable connection = source.Connect(heard);

        // Half a second of tone, pushed a period at a time as a decoder would.
        using (PeriodicTimer period = new(TimeSpan.FromMilliseconds(10), TimeProvider.System))
        {
            for (
                int chunk = 0;
                chunk < 50 && await period.WaitForNextTickAsync(TestContext.CancellationToken);
                chunk++
            )
            {
                float[] samples = new float[480 * 2];
                for (int s = 0; s < 480; s++)
                {
                    float value =
                        0.02f * MathF.Sin(2 * MathF.PI * 1000 * ((chunk * 480) + s) / 48_000f);
                    samples[s * 2] = value;
                    samples[(s * 2) + 1] = value;
                }

                sink.OnFrame(
                    new AudioFrame(
                        samples,
                        WasapiClient.Format.SampleRate,
                        WasapiClient.Format.Channels,
                        MediaTimestamp.Captured(MediaClock.System.Now)
                    )
                );
            }
        }

        await heard.Done.WaitAsync(
            TimeSpan.FromSeconds(5),
            TimeProvider.System,
            TestContext.CancellationToken
        );
        // A 0.02 sine is 0.0141 RMS; half that after the volume leaves room for the mixer's limiter. An
        // output that applies its volume in hardware hands loopback the full level, which passes too.
        double expected = 0.02 / Math.Sqrt(2) * volume.Gain;
        Assert.IsGreaterThan(
            expected / 2,
            heard.Rms,
            string.Create(
                CultureInfo.InvariantCulture,
                $"the tone came back (output at {volume.LevelDecibels:0.0} dB)"
            )
        );
        Assert.AreEqual(TimestampKind.Capture, heard.Kind);
        Assert.IsTrue(heard.Monotonic, "capture times rise");
        // Loopback audio is stamped with when it plays at the device, which can be ahead of now by the
        // output buffer; either way it is on the media clock, within a second of it.
        TimeSpan offset = MediaClock.System.Now - heard.Last;
        Assert.IsLessThan(
            TimeSpan.FromSeconds(1),
            offset.Duration(),
            $"The last capture is {offset} from now."
        );
    }

    // Measures the loudest quarter second it hears after the tone starts.
    private sealed class Heard(int samples) : IAudioFrameConsumer
    {
        private readonly TaskCompletionSource _done = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private double _sum;
        private int _count;

        public Task Done => _done.Task;

        public double Rms { get; private set; }

        public TimestampKind Kind { get; private set; }

        public bool Monotonic { get; private set; } = true;

        public MediaTime Last { get; private set; }

        public void OnFrame(in AudioFrame frame)
        {
            Kind = frame.Timestamp.Kind;
            Monotonic &= frame.Timestamp.Time > Last;
            Last = frame.Timestamp.Time;
            foreach (float value in frame.Floats)
            {
                if (value != 0 || _count > 0)
                {
                    _sum += value * value;
                    _count++;
                }
            }

            if (_count >= samples * 2)
            {
                Rms = Math.Sqrt(_sum / _count);
                _done.TrySetResult();
            }
        }
    }
}
