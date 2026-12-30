using System.Buffers;
using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>An owned access unit in pooled memory.</summary>
public sealed class EncodedVideoFrameLease : IDisposable
{
    private readonly byte[] _buffer;
    private readonly int _length;
    private int _disposed;

    internal EncodedVideoFrameLease(in EncodedVideoFrame frame)
    {
        _buffer = ArrayPool<byte>.Shared.Rent(frame.Data.Length);
        _length = frame.Data.Length;
        frame.Data.CopyTo(_buffer);
        Codec = frame.Codec;
        Keyframe = frame.Keyframe;
        Timestamp = frame.Timestamp;
        Orientation = frame.Orientation;
    }

    /// <summary>How to turn the decoded picture upright.</summary>
    public VideoOrientation Orientation { get; }

    /// <summary>The codec.</summary>
    public VideoCodecId Codec { get; }

    /// <summary>Whether it can be decoded on its own.</summary>
    public bool Keyframe { get; }

    /// <summary>The timestamp of the frame it encodes.</summary>
    public MediaTimestamp Timestamp { get; }

    /// <summary>The access unit, valid while the lease is.</summary>
    /// <exception cref="ObjectDisposedException">The lease was released.</exception>
    public EncodedVideoFrame Frame
    {
        get
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return new EncodedVideoFrame(_buffer.AsSpan(0, _length), Codec, Keyframe, Timestamp)
            {
                Orientation = Orientation,
            };
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
        }
    }
}
