using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>
/// An owned audio frame in pooled memory; disposing it returns the lease and its memory to a pool, so
/// keeping a frame allocates nothing. A lease is not used after its <see cref="Dispose"/>, as a pooled
/// one holds another frame by then.
/// </summary>
public sealed class AudioFrameLease : IDisposable
{
    private static readonly ConcurrentBag<AudioFrameLease> Spare = [];

    private byte[] _buffer;
    private int _length;
    private int _disposed;

    private AudioFrameLease(int length) => _buffer = ArrayPool<byte>.Shared.Rent(length);

    /// <summary>The samples' format.</summary>
    public AudioFormat Format { get; private set; }

    /// <summary>When the first sample was captured.</summary>
    public MediaTimestamp Timestamp { get; private set; }

    /// <summary>The frame, valid while the lease is.</summary>
    /// <exception cref="ObjectDisposedException">The lease was released.</exception>
    public AudioFrame Frame
    {
        get
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return new AudioFrame(_buffer.AsSpan(0, _length), Format, Timestamp);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Spare.Add(this);
        }
    }

    internal static AudioFrameLease Of(in AudioFrame frame)
    {
        int length = frame.Samples.Length;
        if (Spare.TryTake(out AudioFrameLease? lease))
        {
            if (lease._buffer.Length < length)
            {
                ArrayPool<byte>.Shared.Return(lease._buffer);
                lease._buffer = ArrayPool<byte>.Shared.Rent(length);
            }

            Volatile.Write(ref lease._disposed, 0);
        }
        else
        {
            lease = new AudioFrameLease(length);
        }

        lease._length = length;
        frame.Samples.CopyTo(lease._buffer);
        lease.Format = frame.Format;
        lease.Timestamp = frame.Timestamp;
        return lease;
    }
}
