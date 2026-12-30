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

// Counts the audio that arrives and measures its level and pitch, taking 48 kHz stereo unless told
// otherwise.
internal sealed class RecordingAudioSink(int target, int rate = 48_000, int channels = 2)
    : IAudioSink
{
    private readonly TaskCompletionSource _reached = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private int _frames;
    private double _sumSquares;
    private long _samples;
    private long _crossings;
    private float _previous;

    public AudioConstraints Constraints { get; } = new([rate], [SampleFormat.F32], channels);

    public AudioFormat? LastFormat { get; private set; }

    public Task Reached => _reached.Task;

    public int Frames => Volatile.Read(ref _frames);

    public double Rms => _samples == 0 ? 0 : Math.Sqrt(_sumSquares / _samples);

    // The pitch from upward zero crossings of the first channel, at the rate the sink takes.
    public double Frequency =>
        _samples == 0 ? 0 : _crossings * (double)rate / (_samples / (double)channels);

    public void OnFrame(in AudioFrame frame)
    {
        LastFormat = frame.Format;
        ReadOnlySpan<float> values = frame.Floats;
        for (int i = 0; i < values.Length; i++)
        {
            _sumSquares += values[i] * values[i];
            _samples++;
            if (i % frame.Format.Channels == 0)
            {
                if (_previous < 0 && values[i] >= 0)
                {
                    _crossings++;
                }

                _previous = values[i];
            }
        }

        if (Interlocked.Increment(ref _frames) >= target)
        {
            _reached.TrySetResult();
        }
    }
}
