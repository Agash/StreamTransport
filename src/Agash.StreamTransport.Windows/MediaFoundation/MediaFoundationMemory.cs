using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.MediaFoundation;

/// <summary>
/// A sample's picture in memory, locked for reading until its last holder lets go: the reader while it delivers the
/// frame, and each frame kept. Holding the sample keeps the camera from filling it again.
/// </summary>
internal sealed class MediaFoundationMemory
{
    private readonly ComPtr<IMFSample> _sample;
    private readonly ComPtr<IMFMediaBuffer> _buffer;
    private readonly ComPtr<IMF2DBuffer2> _planar;
    private readonly MediaFoundationPicture _picture;
    private readonly byte* _start;
    private readonly int _length;
    private readonly int _pitch;
    private int _holds = 1;

    /// <summary>Initializes a new instance of the <see cref="MediaFoundationMemory"/> class: locks a sample, held once.</summary>
    /// <param name="sample">The sample, which this holds for itself.</param>
    /// <param name="picture">The picture on it.</param>
    public MediaFoundationMemory(ComPtr<IMFSample> sample, MediaFoundationPicture picture)
    {
        _picture = picture;

        // SAFETY: a locked buffer states its memory, which stays as it is until it is unlocked.
        unsafe
        {
            IMFMediaBuffer* contiguous;
            sample.Object.ConvertToContiguousBuffer(&contiguous);
            _buffer = new ComPtr<IMFMediaBuffer>(contiguous);
            try
            {
                byte* start;
                uint length;
                if (_buffer.TryQuery(out _planar))
                {
                    byte* top;
                    int pitch;
                    _planar.Object.Lock2DSize(
                        MF2DBuffer_LockFlags.MF2DBuffer_LockFlags_Read,
                        &top,
                        &pitch,
                        &start,
                        &length
                    );
                    _pitch = pitch;
                }
                else
                {
                    uint capacity;
                    _buffer.Object.Lock(&start, &capacity, &length);
                    _pitch = picture.Stride;
                }

                _start = start;
                _length = (int)length;
            }
            catch
            {
                _planar.Dispose();
                _buffer.Dispose();
                throw;
            }
        }

        _sample = sample.Share();
    }

    /// <summary>The picture as a frame.</summary>
    /// <param name="timestamp">When it was captured.</param>
    /// <param name="retainer">Who keeps it for a consumer that asks.</param>
    /// <returns>The frame, valid while this is held.</returns>
    public VideoFrame Frame(MediaTimestamp timestamp, IVideoFrameRetainer retainer) =>
        _picture.Frame(Bytes(), _pitch, timestamp, retainer);

    /// <summary>A plane of the picture.</summary>
    /// <param name="index">Which.</param>
    /// <returns>Its bytes, while this is held.</returns>
    public ReadOnlySpan<byte> GetPlane(int index) => _picture.Plane(Bytes(), _pitch, index);

    /// <summary>Holds the picture once more.</summary>
    public void Hold() => Interlocked.Increment(ref _holds);

    /// <summary>Lets go of the picture; the last to do so unlocks it and gives the sample back.</summary>
    public void Release()
    {
        if (Interlocked.Decrement(ref _holds) != 0)
        {
            return;
        }

        try
        {
            // SAFETY: the buffer was locked when this was made, and is unlocked once, by the last holder.
            unsafe
            {
                if (_planar.IsNull)
                {
                    _buffer.Object.Unlock();
                }
                else
                {
                    _planar.Object.Unlock2D();
                }
            }
        }
        finally
        {
            _planar.Dispose();
            _buffer.Dispose();
            _sample.Dispose();
        }
    }

    // SAFETY: the buffer's own memory, locked while this is held.
    private ReadOnlySpan<byte> Bytes() => unsafe(new ReadOnlySpan<byte>(_start, _length));
}
