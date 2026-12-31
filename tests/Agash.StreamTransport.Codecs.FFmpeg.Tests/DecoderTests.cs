using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Codecs.FFmpeg.Tests;

[TestClass]
public sealed class DecoderTests
{
    private const int FrameCount = 20;

    public static IEnumerable<object[]> Cases =>
        from row in Backends.DecoderCodecs
        select new object[] { row.Backend, row.Codec };

    // GPU transcodes: a decoder and an encoder of one platform API on the same storage.
    public static IEnumerable<object[]> GpuTranscodes =>
        from transcode in new (
            DecoderBackend Decoder,
            VideoStorageKind Storage,
            EncoderBackend Encoder
        )[]
        {
            (DecoderBackend.D3D12, VideoStorageKind.D3D12, EncoderBackend.D3D12),
            (DecoderBackend.D3D11, VideoStorageKind.D3D11, EncoderBackend.Nvenc),
            (DecoderBackend.D3D11, VideoStorageKind.D3D11, EncoderBackend.Amf),
            (DecoderBackend.Vaapi, VideoStorageKind.DmaBuf, EncoderBackend.Vaapi),
            (DecoderBackend.Vulkan, VideoStorageKind.DmaBuf, EncoderBackend.Vulkan),
            (DecoderBackend.VideoToolbox, VideoStorageKind.IOSurface, EncoderBackend.VideoToolbox),
        }
        where
            Backends.Decodes(transcode.Decoder, transcode.Storage)
            && Backends.Encodes(transcode.Encoder, transcode.Storage)
        select new object[] { transcode.Decoder, transcode.Storage, transcode.Encoder };

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void Decode_ToSystemMemory_GivesThePicturesAndTimesEncoded(
        DecoderBackend backend,
        VideoCodecId codec
    )
    {
        List<(byte[] Data, MediaTimestamp Timestamp)> stream = Streams.Encode(codec, FrameCount);
        FFmpegVideoDecoderFactory factory = new(backend);
        var output = VideoConstraints.Cpu(PixelFormat.Nv12);
        if (factory.QueryCapabilities(new VideoCodecFormat(codec), output) is null)
        {
            Assert.Inconclusive($"{backend} cannot decode {codec} on this machine.");
        }

        using IVideoDecoder decoder = factory.Create(new VideoCodecFormat(codec), output);
        LumaRecorder recorder = new();
        foreach ((byte[] data, MediaTimestamp timestamp) in stream)
        {
            decoder.Decode(
                new EncodedVideoFrame(data, codec, keyframe: false, timestamp),
                recorder
            );
        }

        decoder.Flush(recorder);
        Assert.HasCount(FrameCount, recorder.Frames);
        for (int i = 0; i < FrameCount; i++)
        {
            Assert.AreEqual(Pictures.Timestamp(i), recorder.Frames[i].Timestamp);
            Assert.AreEqual(VideoStorageKind.Cpu, recorder.Frames[i].Storage);
            Assert.AreEqual(Pictures.MeanLuma(i), recorder.Frames[i].MeanLuma, 6.0, $"Frame {i}.");
        }
    }

    // FFmpeg skips a frame whose slice it cannot read and reports success, and every frame after it that refers to it.
    [TestMethod]
    [DataRow("H264")]
    [DataRow("H265")]
    public void Decode_FramesDamagedInTheirSlices_IsRefusedWithinThreeFrames(string name)
    {
        VideoCodecId codec = name == "H264" ? VideoCodecId.H264 : VideoCodecId.H265;
        List<(byte[] Data, MediaTimestamp Timestamp)> stream = Streams.Encode(codec, FrameCount);
        FFmpegVideoDecoderFactory factory = new(DecoderBackend.Software);
        using IVideoDecoder decoder = factory.Create(
            new VideoCodecFormat(codec),
            VideoConstraints.Cpu(PixelFormat.I420)
        );
        LumaRecorder recorder = new();
        int refused = -1;
        for (int i = 0; i < FrameCount && refused < 0; i++)
        {
            (byte[] data, MediaTimestamp timestamp) = stream[i];
            if (i is 5 or 6)
            {
                // Past the start code and the NAL unit's header: the slice header.
                data.AsSpan(6, Math.Min(8, data.Length - 6)).Fill(0xFF);
            }

            try
            {
                decoder.Decode(
                    new EncodedVideoFrame(data, codec, keyframe: false, timestamp),
                    recorder
                );
            }
            catch (Exception exception)
                when (exception is InvalidDataException or global::FFmpeg.Interop.FFmpegException)
            {
                refused = i;
            }
        }

        Assert.IsInRange(5, 7, refused);
    }

    [TestMethod]
    public void Retain_DecodedFrame_KeepsItsPixelsAfterTheDecoderMovesOn()
    {
        List<(byte[] Data, MediaTimestamp Timestamp)> stream = Streams.Encode(
            VideoCodecId.H264,
            FrameCount
        );
        FFmpegVideoDecoderFactory factory = new(DecoderBackend.Software);
        using IVideoDecoder decoder = factory.Create(
            new VideoCodecFormat(VideoCodecId.H264),
            VideoConstraints.Cpu(PixelFormat.I420)
        );
        Keeper keeper = new();
        foreach ((byte[] data, MediaTimestamp timestamp) in stream)
        {
            decoder.Decode(
                new EncodedVideoFrame(data, VideoCodecId.H264, keyframe: false, timestamp),
                keeper
            );
        }

        decoder.Flush(keeper);
        Assert.HasCount(FrameCount, keeper.Leases);
        for (int i = 0; i < FrameCount; i++)
        {
            using VideoFrameLease lease = keeper.Leases[i];
            Assert.AreEqual(
                Pictures.MeanLuma(i),
                LumaRecorder.MeanLuma(lease.Frame),
                6.0,
                $"Frame {i}."
            );
        }
    }

    // GPU frames from the decoder straight into an encoder on the same GPU, and the result decoded in
    // software: a transcode that never leaves the GPU.
    [TestMethod]
    [DynamicData(nameof(GpuTranscodes))]
    public void Transcode_OnTheGpu_KeepsThePictures(
        DecoderBackend decoderBackend,
        VideoStorageKind storage,
        EncoderBackend encoderBackend
    )
    {
        VideoCodecId codec = VideoCodecId.H265;
        FFmpegVideoEncoderFactory encoders = new(encoderBackend);
        VideoEncoderInfo? encoderInfo = encoders.QueryCapabilities(
            new VideoCodecFormat(codec),
            device: null
        );
        if (encoderInfo is null || !encoderInfo.Input.Storages.Contains(storage))
        {
            Assert.Inconclusive($"{encoderBackend} does not take {storage} {codec} frames here.");
        }

        // Null on a single-GPU Mac, which has neither a LUID nor a DRM device.
        GpuIdentity? gpu = encoderInfo.Input.Device;
        VideoConstraints gpuOutput = new([storage], [PixelFormat.Nv12], gpu);
        FFmpegVideoDecoderFactory decoders = new(decoderBackend);
        VideoDecoderInfo? decoderInfo = decoders.QueryCapabilities(
            new VideoCodecFormat(codec),
            gpuOutput
        );
        if (decoderInfo is null || !decoderInfo.Output.Storages.Contains(storage))
        {
            Assert.Inconclusive(
                $"{decoderBackend} cannot decode {codec} into {storage} on that GPU."
            );
        }

        using IVideoDecoder decoder = decoders.Create(new VideoCodecFormat(codec), gpuOutput);
        using IVideoEncoder encoder = encoders.Create(
            new VideoEncoderConfiguration(
                new VideoCodecFormat(codec),
                Pictures.Size,
                new RateTarget(4_000_000, 30)
            ),
            gpu
        );
        Collector collector = new();
        Relay relay = new(encoder, collector);
        foreach ((byte[] data, MediaTimestamp timestamp) in Streams.Encode(codec, FrameCount))
        {
            decoder.Decode(new EncodedVideoFrame(data, codec, keyframe: false, timestamp), relay);
        }

        decoder.Flush(relay);

        encoder.Flush(collector);
        Assert.AreEqual(storage, relay.Storage);

        // What does not know its GPU says so: a processor would look for one that is made up.
        Assert.AreEqual(decoderInfo.Output.Device, relay.Device);
        List<(int Width, int Height, double MeanLuma)> decoded = Reference.Decode(
            codec,
            collector.Units.Select(static u => u.Data)
        );
        Assert.HasCount(FrameCount, decoded);
        for (int i = 0; i < FrameCount; i++)
        {
            Assert.AreEqual(Pictures.MeanLuma(i), decoded[i].MeanLuma, 8.0, $"Frame {i}.");
        }
    }

    [TestMethod]
    [DataRow(DecoderBackend.Vaapi)]
    [DataRow(DecoderBackend.Vulkan)]
    public void Dispose_WithFramesOnTheirWay_HandsThemOverInOrder(DecoderBackend backend)
    {
        // DMA-BUF frames are handed over by a worker once their decode has finished; disposing right
        // after the last access unit still delivers every one, in decode order.
        FFmpegVideoDecoderFactory factory = new(backend);
        VideoCodecFormat format = new(VideoCodecId.H264);
        VideoConstraints dmaBuf = new([VideoStorageKind.DmaBuf], [PixelFormat.Nv12], Device: null);
        if (factory.QueryCapabilities(format, dmaBuf) is null)
        {
            Assert.Inconclusive($"{backend} gives no DMA-BUF frames on this machine.");
        }

        List<(byte[] Data, MediaTimestamp Timestamp)> stream = Streams.Encode(
            VideoCodecId.H264,
            FrameCount
        );
        Stamps stamps = new();
        using (IVideoDecoder decoder = factory.Create(format, dmaBuf))
        {
            foreach ((byte[] data, MediaTimestamp timestamp) in stream)
            {
                decoder.Decode(
                    new EncodedVideoFrame(data, VideoCodecId.H264, keyframe: false, timestamp),
                    stamps
                );
            }
        }

        Assert.AreSequenceEqual(
            [.. stream.Select(static unit => unit.Timestamp)],
            [.. stamps.Values]
        );
    }

    private sealed class Stamps : IVideoFrameConsumer
    {
        public List<MediaTimestamp> Values { get; } = [];

        public void OnFrame(in VideoFrame frame) => Values.Add(frame.Timestamp);
    }

    private sealed class LumaRecorder : IVideoFrameConsumer
    {
        public List<(
            MediaTimestamp Timestamp,
            VideoStorageKind Storage,
            double MeanLuma
        )> Frames { get; } = [];

        public static double MeanLuma(in VideoFrame frame)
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

            return sum / (double)(frame.Format.VisibleRect.Width * frame.Format.VisibleRect.Height);
        }

        public void OnFrame(in VideoFrame frame) =>
            Frames.Add((frame.Timestamp, frame.Storage.Kind, MeanLuma(frame)));
    }

    private sealed class Keeper : IVideoFrameConsumer
    {
        public List<VideoFrameLease> Leases { get; } = [];

        public void OnFrame(in VideoFrame frame) => Leases.Add(frame.Retain());
    }

    private sealed class Relay(IVideoEncoder encoder, Collector collector) : IVideoFrameConsumer
    {
        public VideoStorageKind Storage { get; private set; }

        public GpuIdentity? Device { get; private set; }

        public void OnFrame(in VideoFrame frame)
        {
            Storage = frame.Storage.Kind;
            Device = frame.Storage.Device;
            encoder.Encode(in frame, default, collector);
        }
    }
}
