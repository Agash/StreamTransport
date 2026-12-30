using System.Collections.Concurrent;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.MediaFoundation;

/// <summary>Hands a reader's samples on as frames, one at a time.</summary>
internal sealed class MediaFoundationSamples : IVideoFrameRetainer
{
    // How far a sample time may stand from now and still be taken for a capture time on the media clock.
    private static readonly TimeSpan _plausibleSkew = TimeSpan.FromSeconds(2);

    // The sample whose frame the consumer is being handed, for Retain.
    private ComPtr<IMFSample> _delivering;

    /// <summary>Hands a sample on.</summary>
    /// <param name="sample">The sample, borrowed.</param>
    /// <param name="time">Its time, in 100 ns units.</param>
    /// <param name="reader">The reader it came from.</param>
    /// <param name="consumer">Who takes the frame.</param>
    public void Deliver(
        ComPtr<IMFSample> sample,
        long time,
        MediaFoundationReader reader,
        IVideoFrameConsumer consumer
    )
    {
        MediaTimestamp timestamp = Timestamp(time);
        using ComPtr<IMFMediaBuffer> buffer = First(sample);
        if (reader.Gpu is { } gpu && buffer.TryQuery(out ComPtr<IMFDXGIBuffer> texture))
        {
            using (texture)
            {
                HandTexture(texture, gpu, sample, reader.Picture, timestamp, consumer);
            }
        }
        else
        {
            HandMemory(sample, reader.Picture, timestamp, consumer);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Keeps the sample, which holds the texture its frame is in; Media Foundation reuses the texture once every
    /// hold on the sample is released.
    /// </remarks>
    public VideoFrameLease Retain(in VideoFrame frame) =>
        _delivering.IsNull
            ? throw new InvalidOperationException(
                "A Media Foundation frame can only be kept while it is being delivered."
            )
            : Lease.Of(in frame, _delivering.Share());

    // A sample time is 100 ns ticks of the performance counter, as the media clock counts.
    private static MediaTimestamp Timestamp(long hundredNanoseconds)
    {
        MediaTime now = MediaClock.System.Now;
        MediaTime captured = new(hundredNanoseconds * 100);
        return (now - captured).Duration() < _plausibleSkew
            ? MediaTimestamp.Captured(captured)
            : MediaTimestamp.Observed(now);
    }

    private static ComPtr<IMFMediaBuffer> First(ComPtr<IMFSample> sample)
    {
        IMFMediaBuffer* buffer;

        // SAFETY: the call returns the buffer with a reference.
        unsafe
        {
            sample.Object.GetBufferByIndex(0, &buffer);
            return new ComPtr<IMFMediaBuffer>(buffer);
        }
    }

    private static void HandMemory(
        ComPtr<IMFSample> sample,
        MediaFoundationPicture picture,
        MediaTimestamp timestamp,
        IVideoFrameConsumer consumer
    )
    {
        byte* start;
        uint length;

        // SAFETY: a locked buffer states its memory, which stays as it is until it is unlocked.
        unsafe
        {
            IMFMediaBuffer* contiguous;
            sample.Object.ConvertToContiguousBuffer(&contiguous);
            using ComPtr<IMFMediaBuffer> buffer = new(contiguous);
            if (buffer.TryQuery(out ComPtr<IMF2DBuffer2> planar))
            {
                using (planar)
                {
                    byte* top;
                    int pitch;
                    planar.Object.Lock2DSize(
                        MF2DBuffer_LockFlags.MF2DBuffer_LockFlags_Read,
                        &top,
                        &pitch,
                        &start,
                        &length
                    );
                    try
                    {
                        VideoFrame frame = picture.Frame(
                            new ReadOnlySpan<byte>(start, (int)length),
                            pitch,
                            timestamp
                        );
                        consumer.OnFrame(in frame);
                    }
                    finally
                    {
                        planar.Object.Unlock2D();
                    }
                }

                return;
            }

            uint capacity;
            buffer.Object.Lock(&start, &capacity, &length);
            try
            {
                VideoFrame frame = picture.Frame(
                    new ReadOnlySpan<byte>(start, (int)length),
                    picture.Stride,
                    timestamp
                );
                consumer.OnFrame(in frame);
            }
            finally
            {
                buffer.Object.Unlock();
            }
        }
    }

    // A frame in a texture of the reader's device. The transforms finished it on that device's context,
    // which orders it before anything a consumer then does there.
    private void HandTexture(
        ComPtr<IMFDXGIBuffer> buffer,
        GpuIdentity gpu,
        ComPtr<IMFSample> sample,
        MediaFoundationPicture picture,
        MediaTimestamp timestamp,
        IVideoFrameConsumer consumer
    )
    {
        ID3D11Texture2D* resource;
        uint subresource;
        D3D11_TEXTURE2D_DESC description;

        // SAFETY: the calls fill in what they are given, and return the texture with a reference.
        unsafe
        {
            buffer.Object.GetResource(ComPtr<ID3D11Texture2D>.Id, (void**)&resource);
            using ComPtr<ID3D11Texture2D> texture = new(resource);
            buffer.Object.GetSubresourceIndex(&subresource);
            texture.Object.GetDesc(&description);

            // Media Foundation may align its textures past the picture.
            VideoSize size = picture.Format.CodedSize;
            VideoFrame frame = new(
                new VideoStorage(new D3D11Image(texture.Address, (int)subresource, gpu)),
                new VideoFormat(
                    PixelFormat.Nv12,
                    new VideoSize((int)description.Width, (int)description.Height),
                    new VideoRect(0, 0, size.Width, size.Height)
                ),
                timestamp,
                color: picture.Color,
                retainer: this
            );
            _delivering = sample;
            try
            {
                consumer.OnFrame(in frame);
            }
            finally
            {
                _delivering = default;
            }
        }
    }

    // A kept frame: a hold on its sample, which keeps Media Foundation from reusing the texture.
    private sealed class Lease : VideoFrameLease, IVideoFrameRetainer
    {
        // Released leases, for the next frame kept.
        private static readonly ConcurrentBag<Lease> _spare = [];

        private ComPtr<IMFSample> _sample;

        private Lease(in VideoFrame frame, ComPtr<IMFSample> sample)
            : base(
                frame.Storage,
                frame.Format,
                frame.Timestamp,
                frame.Color,
                frame.Orientation,
                frame.Duration
            ) => _sample = sample;

        protected override IVideoFrameRetainer KeepAgain => this;

        // A lease on a frame of the sample, which it owns from here.
        public static Lease Of(in VideoFrame frame, ComPtr<IMFSample> sample)
        {
            if (!_spare.TryTake(out Lease? lease))
            {
                return new Lease(in frame, sample);
            }

            lease._sample = sample;
            lease.Reuse(in frame);
            return lease;
        }

        public VideoFrameLease Retain(in VideoFrame frame) => Of(in frame, _sample.Share());

        protected override void Release()
        {
            ComPtr<IMFSample> sample = _sample;
            _sample = default;
            _spare.Add(this);
            sample.Dispose();
        }
    }
}
