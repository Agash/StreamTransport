using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// The encoder that takes over from the running one. A rate an encoder takes only when opened is applied by opening the
/// next one on a worker, on the same input, and going on with it at the next frame once it is ready: the running encoder
/// keeps encoding meanwhile, so a rate change costs a keyframe and no stall. Used by one thread at a time.
/// </summary>
/// <param name="opener">Opens it.</param>
/// <param name="name">The encoder's name.</param>
/// <param name="logger">Logging.</param>
internal sealed partial class StandbyEncoder(EncoderOpener opener, string name, ILogger logger)
    : IDisposable
{
    // Set while no worker is opening. What the worker leaves is written before and read after it.
    private readonly ManualResetEventSlim _done = new(initialState: true);

    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "Discard disposes it, and TryTake hands it over."
    )]
    private OpenedEncoder? _opened;

    /// <summary>Gets why the next encoder opens; null while none was asked for.</summary>
    public string? Reason { get; private set; }

    /// <summary>Opens the next encoder.</summary>
    /// <param name="session">The session it is for.</param>
    /// <param name="rate">Its rate.</param>
    /// <param name="reason">Why it opens.</param>
    public void Open(EncoderSession session, RateTarget rate, string reason)
    {
        Reason = reason;
        _done.Reset();
        (EncoderInput input, VideoStorageKind storage, VideoColor color) = (
            session.Input,
            session.Storage,
            session.Color
        );
        _ = ThreadPool.UnsafeQueueUserWorkItem(
            _ =>
            {
                try
                {
                    _opened = opener.Open(input, storage, rate, color, reason);
                }
                catch (Exception exception)
                    when (exception
                            is FF.FFmpegException
                                or NotSupportedException
                                or InvalidOperationException
                                or ArgumentException
                    )
                {
                    LogFailed(logger, exception, name, rate.BitsPerSecond);
                }
                finally
                {
                    _done.Set();
                }
            },
            state: null
        );
    }

    /// <summary>Takes the encoder once the worker is done.</summary>
    /// <param name="opened">The encoder; null when it could not be opened.</param>
    /// <returns>Whether one was asked for and the worker is done.</returns>
    public bool TryTake(out OpenedEncoder? opened)
    {
        opened = null;
        if (Reason is null || !_done.IsSet)
        {
            return false;
        }

        (opened, _opened) = (_opened, null);
        Reason = null;
        return true;
    }

    /// <summary>Waits until the worker is done.</summary>
    public void Wait() => _done.Wait();

    /// <summary>Lets go of the encoder, and of the session's input, which the worker may be using.</summary>
    public void Discard()
    {
        _done.Wait();
        _opened?.Encoder.Dispose();
        _opened = null;
        Reason = null;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Discard();
        _done.Dispose();
    }

    [LoggerMessage(
        EventId = 1004,
        Level = LogLevel.Warning,
        Message = "{Encoder} did not open at {BitsPerSecond} b/s alongside the running encoder; it reopens on the next frame"
    )]
    private static partial void LogFailed(
        ILogger logger,
        Exception exception,
        string encoder,
        long bitsPerSecond
    );
}
