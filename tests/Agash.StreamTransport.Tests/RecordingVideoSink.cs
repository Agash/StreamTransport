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

// Keeps what arrives: the luma of each picture, and when it arrived.
internal sealed class RecordingVideoSink : IVideoSink
{
    private readonly Lock _gate = new();
    private readonly List<double> _lumas = [];
    private readonly TaskCompletionSource _reached = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly int _target;

    public RecordingVideoSink(int target) => _target = target;

    public VideoConstraints Constraints { get; } =
        VideoConstraints.Cpu(PixelFormat.I420, PixelFormat.Nv12);

    public Task Reached => _reached.Task;

    public ImmutableArray<double> Lumas
    {
        get
        {
            lock (_gate)
            {
                return [.. _lumas];
            }
        }
    }

    public VideoFormat LastFormat { get; private set; }

    public VideoOrientation LastOrientation { get; private set; }

    public void OnFrame(in VideoFrame frame)
    {
        _ = frame.Storage.TryGetValue(out CpuImage image);
        int stride = image.Planes[0].Stride;
        ReadOnlySpan<byte> luma = frame.GetPlane(0);
        long sum = 0;
        for (int y = 0; y < frame.Format.VisibleRect.Height; y++)
        {
            foreach (byte value in luma.Slice(y * stride, frame.Format.VisibleRect.Width))
            {
                sum += value;
            }
        }

        lock (_gate)
        {
            LastFormat = frame.Format;
            LastOrientation = frame.Orientation;
            _lumas.Add(
                sum / (double)(frame.Format.VisibleRect.Width * frame.Format.VisibleRect.Height)
            );
            if (_lumas.Count >= _target)
            {
                _reached.TrySetResult();
            }
        }
    }
}
