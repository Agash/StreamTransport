using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Direct3D12;
using Agash.StreamTransport.Windows.Native;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Windows.MediaFoundation;

/// <summary>
/// An open Media Foundation camera. A thread reads samples while a consumer is connected and hands each
/// to every consumer. A sample's time is the camera's capture time on the system's performance counter,
/// which is the media clock on Windows.
/// </summary>
/// <remarks>
/// When every consumer takes NV12 in Direct3D 11 textures on one adapter (a hardware encoder does), the
/// camera is read through Media Foundation's Direct3D 11 transforms on that adapter's shared device: its
/// video processor uploads the picture and converts it to NV12 on the GPU, and the encoder reads the
/// texture where it is, on the same device. Otherwise frames are handed over in the sample's own memory,
/// as the camera sends them. The reader is made again when the consumers change which they take.
/// </remarks>
internal sealed partial class MediaFoundationVideoInput : IVideoInput, IVideoFrameConsumer
{
    // How long a stop waits for the reader to cancel the sample it asked for.
    private static readonly TimeSpan _flushWait = TimeSpan.FromSeconds(5);

    private readonly ILogger _logger;
    private readonly VideoConsumers _consumers;
    private readonly VideoInputMode _mode;
    private readonly uint _nativeType;

    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "The consumers dispose it once the reader has stopped."
    )]
    private readonly MediaFoundationCallback _callback;
    private readonly MediaFoundationSamples _samples = new();

    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "A reader that did not answer its flush in time may still signal it."
    )]
    private readonly ManualResetEventSlim _flushed = new();

    // The reader, and the lock its answers run under: one sample is asked for at a time, so they never overlap,
    // and stopping takes the lock to know no answer is running.
    private readonly Lock _answers = new();

    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "Stopping disposes it, which happens when the last consumer goes and when the input is disposed."
    )]
    private MediaFoundationReader? _reader;
    private bool _stopping;
    private bool _firstFrameLogged;

    public MediaFoundationVideoInput(
        VideoInputInfo info,
        VideoInputMode mode,
        ILoggerFactory loggers
    )
    {
        Info = info;
        _mode = mode;
        _logger = loggers.CreateLogger<MediaFoundationVideoInput>();
        // A reader of its own checks the mode; reading opens another.
        using MediaFoundationReader reader = new(info.Id);
        _nativeType = reader
            .NativeModes()
            .Where(native => native.Mode == mode)
            .Select(static native => (uint?)native.Type)
            .FirstOrDefault()
            ?? throw new NotSupportedException($"{info.Name} no longer offers {mode}.");
        reader.Choose(_nativeType);
        _callback = new MediaFoundationCallback(Answered, _flushed.Set);

        // Not _flushed: a reader that did not answer its flush in time may still signal it.
        _consumers = new VideoConsumers(Run, LogConsumerFailed, _callback.Dispose);
        LogOpened(info.Name, mode);
    }

    public VideoInputInfo Info { get; }

    public VideoInputMode? Mode => _mode;

    public IDisposable Connect(IVideoFrameConsumer consumer, VideoConstraints constraints) =>
        _consumers.Connect(consumer, constraints);

    /// <summary>Hands a frame of the reader to every consumer that takes it.</summary>
    /// <param name="frame">The frame.</param>
    public void OnFrame(in VideoFrame frame)
    {
        if (!_firstFrameLogged)
        {
            _firstFrameLogged = true;
            LogFirstFrame(Info.Name, frame.Storage.Kind, frame.Format);
        }

        // A consumer that joined while the reader still delivers what it does not take waits for the reader it asked
        // for.
        _consumers.Deliver(in frame, static (in f, consumer, constraints) =>
        {
            if (constraints.Accepts(f.Storage, f.Format.PixelFormat))
            {
                consumer.OnFrame(in f);
            }
        });
    }

    public void Dispose() => _consumers.Dispose();

    // The adapter every consumer takes NV12 Direct3D 11 textures on, or null when one of them does not.
    private static GpuIdentity? SharedGpu(ImmutableArray<VideoConstraints> connected)
    {
        GpuIdentity? shared = null;
        foreach (VideoConstraints constraints in connected)
        {
            if (
                constraints.Device is not { Kind: GpuIdentityKind.DxgiAdapterLuid } device
                || !constraints.Storages.Contains(VideoStorageKind.D3D11)
                || !D3D11Bridge.IsAvailable(device)
                || !constraints.PixelFormats.Contains(PixelFormat.Nv12)
                || (shared is { } other && other != device)
            )
            {
                return null;
            }

            shared = device;
        }

        return shared;
    }

    // Starts, stops or remakes the reading for the consumers connected now.
    private void Run(ImmutableArray<VideoConstraints> connected)
    {
        GpuIdentity? wanted = SharedGpu(connected);
        if (_reader is { } current && (connected.IsEmpty || wanted != current.Gpu))
        {
            StopReading();
        }

        if (connected.IsEmpty || _reader is not null)
        {
            return;
        }

        MediaFoundationReader reader = OpenReader(wanted);
        lock (_answers)
        {
            _reader = reader;
            _stopping = false;
            _firstFrameLogged = false;
            Request(reader);
        }
    }

    // A reader of the camera's mode, on a GPU's Direct3D 11 transforms or in memory. A reader that
    // cannot be made on the GPU (no video processor there) leaves the camera read in memory.
    private MediaFoundationReader OpenReader(GpuIdentity? gpu)
    {
        if (gpu is { } adapter)
        {
            try
            {
                MediaFoundationReader reader = Open(adapter);
                LogReadingOnGpu(Info.Name, adapter);
                return reader;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                LogGpuReaderFailed(exception, Info.Name, adapter);
            }
        }

        return Open(on: null);

        MediaFoundationReader Open(GpuIdentity? on)
        {
            MediaFoundationReader reader = new(Info.Id, _callback, on);
            try
            {
                reader.Choose(_nativeType);
                return reader;
            }
            catch
            {
                reader.Dispose();
                throw;
            }
        }
    }

    // Stops reading: no further sample is asked for, the one asked for is cancelled with a flush (a camera
    // that sends nothing never answers it), and once the flush is done and no answer runs, the reader goes.
    private void StopReading()
    {
        if (_reader is not { } reader)
        {
            return;
        }

        lock (_answers)
        {
            _stopping = true;
        }

        _flushed.Reset();
        HResult flushing = reader.Flush();
        if (flushing.Failed)
        {
            LogReadFailed(flushing.ToException(), Info.Name);
        }
        else if (!_flushed.Wait(_flushWait))
        {
            LogFlushTimedOut(Info.Name);
        }

        lock (_answers)
        {
            _reader = null;
            reader.Dispose();
        }
    }

    // Asks for the next sample; the callback answers. Called under _answers.
    private void Request(MediaFoundationReader reader)
    {
        HResult asked = reader.Request();
        if (asked.Failed)
        {
            LogReadFailed(asked.ToException(), Info.Name);
        }
    }

    // A sample asked for, or the failure to get one, on a Media Foundation work queue thread.
    private void Answered(MediaFoundationAnswer answer)
    {
        try
        {
            lock (_answers)
            {
                if (!_stopping && _reader is { } reader && Take(answer, reader))
                {
                    Request(reader);
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Nothing may escape into Media Foundation's thread; no further sample is asked for.
            LogReadFailed(exception, Info.Name);
        }
    }

    // Whether the camera goes on after an answer.
    private bool Take(MediaFoundationAnswer answer, MediaFoundationReader reader)
    {
        if (answer.Status.Failed)
        {
            LogReadFailed(answer.Status.ToException(), Info.Name);
            return false;
        }

        if (answer.Flags.HasFlag(MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED))
        {
            reader.ReadPicture();
        }

        if (answer.Flags.HasFlag(MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ENDOFSTREAM))
        {
            LogEnded(Info.Name);
            return false;
        }

        if (!answer.Sample.IsNull)
        {
            _samples.Deliver(answer.Sample, answer.Time, reader, this);
        }

        return true;
    }

    [LoggerMessage(2345, LogLevel.Information, "Opened {Camera} in {Mode}.")]
    private partial void LogOpened(string camera, VideoInputMode mode);

    [LoggerMessage(2346, LogLevel.Error, "Reading {Camera} failed; its capture stops.")]
    private partial void LogReadFailed(Exception exception, string camera);

    [LoggerMessage(2347, LogLevel.Warning, "A consumer failed to take a Media Foundation frame.")]
    private partial void LogConsumerFailed(Exception exception);

    [LoggerMessage(
        2348,
        LogLevel.Information,
        "Reading {Camera} through Direct3D 11 on {Adapter}; frames stay on the GPU."
    )]
    private partial void LogReadingOnGpu(string camera, GpuIdentity adapter);

    [LoggerMessage(
        2349,
        LogLevel.Warning,
        "{Camera} cannot be read through Direct3D 11 on {Adapter}; it is read in memory."
    )]
    private partial void LogGpuReaderFailed(
        Exception exception,
        string camera,
        GpuIdentity adapter
    );

    [LoggerMessage(
        2351,
        LogLevel.Warning,
        "{Camera} did not cancel its pending read in time; its reader is released regardless."
    )]
    private partial void LogFlushTimedOut(string camera);

    [LoggerMessage(2352, LogLevel.Information, "{Camera} ended its stream.")]
    private partial void LogEnded(string camera);

    [LoggerMessage(2350, LogLevel.Debug, "First frame from {Camera}: {Storage} {Format}.")]
    private partial void LogFirstFrame(string camera, VideoStorageKind storage, VideoFormat format);
}
