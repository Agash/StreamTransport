using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.DependencyInjection;

namespace StreamTransport.Cli;

// Measures this machine's codecs as the registry has them: every registered decoder on a recording,
// every registered encoder on pictures from memory, steady and across rate changes. Each line gives the
// rate, the call times, the CPU the process used and what it allocated per frame, so a change can be
// judged on any platform by the same numbers.
internal static class Bench
{
    public const string Usage = """
        streamtransport bench decode <file>     every decoder on a recording (.h264, .h265, .obu, or any
                                                container FFmpeg reads), such as one made with --record
        streamtransport bench transcode <file>  every encoder that takes GPU frames, fed by a decoder that
                                                gives them on the same GPU: the zero-copy path a relay or a
                                                receiver re-encoding for OBS takes
        streamtransport bench encode [--codec h264|h265|av1] [--size WxH] [--fps n] [--frames n]
                                     [--input <file>]
                                                every encoder on NV12 from memory, steady and with the rate
                                                changing every second as congestion control moves it; the
                                                pictures are generated, or raw NV12 frames of --size read
                                                from --input (as ffmpeg -pix_fmt nv12 -f rawvideo writes),
                                                to compare with other encoders on the same pictures
        """;

    private static readonly VideoStorageKind[] _storages =
    [
        VideoStorageKind.D3D12,
        VideoStorageKind.D3D11,
        VideoStorageKind.DmaBuf,
        VideoStorageKind.IOSurface,
        VideoStorageKind.Cpu,
    ];

    public static int Run(string[] args, IServiceProvider services) =>
        args switch
        {
            ["decode", string file] => Decode(file, services),
            ["encode", .. string[] options] => Encode(CommandOptions.Read(options), services),
            ["transcode", string file] => Transcode(file, services),
            _ => Fail(),
        };

    private static int Fail()
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }

    private static int Decode(string file, IServiceProvider services)
    {
        var recording = Recording.Read(file);
        Console.WriteLine(
            $"{file}: {recording.Units.Count} {recording.Codec} access units, {recording.Units.Count(static u => u.Keyframe)} keyframes"
        );
        VideoCodecFormat format = new(recording.Codec);
        VideoConstraints output = new([.. _storages], [PixelFormat.Nv12], Device: null);
        foreach (IVideoDecoderFactory factory in services.GetServices<IVideoDecoderFactory>())
        {
            if (factory.QueryCapabilities(format, output) is not { } info)
            {
                continue;
            }

            using IVideoDecoder decoder = factory.Create(format, output);
            Counter frames = new();
            Measurement measurement = Measure(
                recording.Units.Count,
                i => decoder.Decode(recording.Unit(i), frames),
                () => decoder.Flush(frames)
            );
            Console.WriteLine($"{info.ImplementationName, -48} {measurement} {frames.Count} out");
        }

        return 0;
    }

    private static int Transcode(string file, IServiceProvider services)
    {
        var recording = Recording.Read(file);
        VideoCodecFormat format = new(recording.Codec);
        // The decoder a pipeline would pick: the best ranked that gives the encoder's storage.
        IVideoDecoderFactory[] decoders =
        [
            .. services
                .GetServices<IVideoDecoderFactory>()
                .OrderByDescending(static factory => factory.Rank),
        ];
        foreach (IVideoEncoderFactory encoders in services.GetServices<IVideoEncoderFactory>())
        {
            if (encoders.QueryCapabilities(format, device: null) is not { } encoder)
            {
                continue;
            }

            foreach (VideoStorageKind storage in encoder.Input.Storages)
            {
                VideoConstraints between = new([storage], [PixelFormat.Nv12], encoder.Input.Device);
                if (
                    storage != VideoStorageKind.Cpu
                    && Array.Find(decoders, d => d.QueryCapabilities(format, between) is not null)
                        is { } decoder
                )
                {
                    Transcode(recording, decoder, encoders, between);
                }
            }
        }

        return 0;
    }

    private static void Transcode(
        Recording recording,
        IVideoDecoderFactory decoders,
        IVideoEncoderFactory encoders,
        VideoConstraints between
    )
    {
        VideoCodecFormat format = new(recording.Codec);
        using IVideoDecoder decoder = decoders.Create(format, between);
        using IVideoEncoder encoder = encoders.Create(
            new VideoEncoderConfiguration(
                format,
                recording.Size,
                new RateTarget(8_000_000, recording.FramesPerSecond)
            ),
            between.Device
        );
        Counter encoded = new();
        Relay relay = new(encoder, encoded);
        Measurement measurement = Measure(
            recording.Units.Count,
            i => decoder.Decode(recording.Unit(i), relay),
            () =>
            {
                decoder.Flush(relay);
                encoder.Flush(encoded);
            }
        );
        Console.WriteLine(
            $"{decoder.Info.ImplementationName} -> {encoder.Info.ImplementationName} ({between.Storages[0]}) {measurement} {encoded.Count} out"
        );
    }

    private static int Encode(CommandOptions options, IServiceProvider services)
    {
        VideoSize size = options.Size("size") ?? new VideoSize(1920, 1080);
        double fps = options.Number("fps") ?? 60;
        EncodeRun run = options.Complete(
            new EncodeRun(
                options.Codec("codec") ?? VideoCodecId.H264,
                size,
                fps,
                (int)(options.Number("frames") ?? 600),
                options.Text("input") is { } file
                    ? RawPictures(file, size)
                    : Pictures(size, (int)fps)
            )
        );
        foreach (IVideoEncoderFactory factory in services.GetServices<IVideoEncoderFactory>())
        {
            if (
                factory.QueryCapabilities(new VideoCodecFormat(run.Codec), device: null)
                is not { } info
            )
            {
                continue;
            }

            // NV12, or I420 converted before timing for an encoder that takes only that.
            PixelFormat input = info.Input.PixelFormats.Contains(PixelFormat.Nv12)
                ? PixelFormat.Nv12
                : PixelFormat.I420;
            if (!info.Input.PixelFormats.Contains(input))
            {
                Console.WriteLine(
                    $"{info.ImplementationName, -48} takes no 8-bit 4:2:0 frames in memory"
                );
                continue;
            }

            byte[][] given =
                input == PixelFormat.Nv12
                    ? run.Pictures
                    : [.. run.Pictures.Select(p => ToI420(p, size))];
            Encode(run, factory, input, given, changing: false);
            Encode(run, factory, input, given, changing: true);
        }

        return 0;
    }

    private static void Encode(
        EncodeRun run,
        IVideoEncoderFactory factory,
        PixelFormat input,
        byte[][] pictures,
        bool changing
    )
    {
        using IVideoEncoder encoder = factory.Create(
            new VideoEncoderConfiguration(
                new VideoCodecFormat(run.Codec),
                run.Size,
                new RateTarget(8_000_000, run.FramesPerSecond)
            ),
            device: null
        );
        int second = Math.Max(1, (int)run.FramesPerSecond);
        Counter units = new();
        Measurement measurement = Measure(run.Frames, i =>
        {
            // The rate swings by two fifths every second, as congestion control moves it.
            if (changing && i > 0 && i % second == 0)
            {
                encoder.Reconfigure(
                    new RateTarget(i / second % 2 == 1 ? 4_800_000 : 8_000_000, run.FramesPerSecond)
                );
            }

            VideoFrame frame = new(
                new CpuImage(PlaneLayout.Packed(input, run.Size)),
                new VideoFormat(input, run.Size.Width, run.Size.Height),
                MediaTimestamp.Observed(new MediaTime((long)(i * 1e9 / run.FramesPerSecond))),
                pictures[i % pictures.Length]
            );
            encoder.Encode(in frame, default, units);
        });
        encoder.Flush(units);
        Console.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{encoder.Info.ImplementationName, -48} {(changing ? "rate changing" : "steady"), -13} {measurement} {units.Keyframes} keyframes ({encoder.Info.RateChange})"
            )
        );
    }

    // Runs the step once per frame, after a few unmeasured ones that open the codec.
    // finish runs inside the timed span, for work the steps leave in flight.
    private static Measurement Measure(int count, Action<int> step, Action? finish = null)
    {
        const int Warmup = 5;
        for (int i = 0; i < Math.Min(Warmup, count); i++)
        {
            step(i);
        }

        double[] times = new double[Math.Max(0, count - Warmup)];
        var self = Process.GetCurrentProcess();
        self.Refresh();
        TimeSpan cpu = self.TotalProcessorTime;
        long allocated = GC.GetTotalAllocatedBytes(precise: true);
        long started = TimeProvider.System.GetTimestamp();
        for (int i = Warmup; i < count; i++)
        {
            long t = TimeProvider.System.GetTimestamp();
            step(i);
            times[i - Warmup] = TimeProvider.System.GetElapsedTime(t).TotalMilliseconds;
        }

        finish?.Invoke();
        double seconds = TimeProvider.System.GetElapsedTime(started).TotalSeconds;
        self.Refresh();
        return new Measurement(
            times,
            seconds,
            (self.TotalProcessorTime - cpu).TotalSeconds / seconds,
            (GC.GetTotalAllocatedBytes(precise: true) - allocated)
                / (double)Math.Max(1, times.Length)
        );
    }

    // NV12's interleaved chroma split into I420's two planes.
    private static byte[] ToI420(byte[] nv12, VideoSize size)
    {
        int area = size.Width * size.Height;
        byte[] i420 = new byte[nv12.Length];
        nv12.AsSpan(0, area).CopyTo(i420);
        int quarter = area / 4;
        for (int i = 0; i < quarter; i++)
        {
            i420[area + i] = nv12[area + (2 * i)];
            i420[area + quarter + i] = nv12[area + (2 * i) + 1];
        }

        return i420;
    }

    // Raw NV12 frames back to back, as many as the file holds.
    [SuppressMessage(
        "Design",
        "MA0045",
        Justification = "The benchmark reads its input before it starts measuring."
    )]
    private static byte[][] RawPictures(string path, VideoSize size)
    {
        int frame = size.Width * size.Height * 3 / 2;
        byte[] file = File.ReadAllBytes(path);
        if (file.Length < frame)
        {
            throw new FormatException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{path} holds no whole {size.Width}x{size.Height} frame."
                )
            );
        }

        byte[][] pictures = new byte[file.Length / frame][];
        for (int i = 0; i < pictures.Length; i++)
        {
            pictures[i] = file.AsSpan(i * frame, frame).ToArray();
        }

        return pictures;
    }

    // A second of pictures with moving detail, so the encoders have something to spend their rate on.
    private static byte[][] Pictures(VideoSize size, int count)
    {
        int area = size.Width * size.Height;
        byte[][] pictures = new byte[count][];
        for (int n = 0; n < count; n++)
        {
            byte[] picture = new byte[area * 3 / 2];
            for (int y = 0; y < size.Height; y++)
            {
                for (int x = 0; x < size.Width; x++)
                {
                    picture[(y * size.Width) + x] = (byte)((x + (n * 4)) ^ (y + (n * 2)));
                }
            }

            picture.AsSpan(area).Fill(128);
            pictures[n] = picture;
        }

        return pictures;
    }

    // What bench encode was asked for.
    private sealed record EncodeRun(
        VideoCodecId Codec,
        VideoSize Size,
        double FramesPerSecond,
        int Frames,
        byte[][] Pictures
    );

    // Decoded frames straight into the encoder, as a relay re-encodes them.
    private sealed class Relay(IVideoEncoder encoder, IEncodedVideoConsumer units)
        : IVideoFrameConsumer
    {
        public void OnFrame(in VideoFrame frame) => encoder.Encode(in frame, default, units);
    }

    private sealed record Measurement(
        double[] Times,
        double Seconds,
        double CpuCores,
        double BytesPerFrame
    )
    {
        public override string ToString()
        {
            double[] sorted = [.. Times.Order()];
            double median = sorted.Length > 0 ? sorted[sorted.Length / 2] : 0;
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{Times.Length / Seconds, 6:0} fps, median {median:0.0} ms, p99 {(sorted.Length > 0 ? sorted[sorted.Length * 99 / 100] : 0):0.0} ms, max {(sorted.Length > 0 ? sorted[^1] : 0):0.0} ms, over 2x median {sorted.Count(t => t > 2 * median)}, CPU {CpuCores * 100:0}% of a core, {BytesPerFrame:0} B allocated a frame,"
            );
        }
    }

    private sealed class Counter : IVideoFrameConsumer, IEncodedVideoConsumer
    {
        public int Count { get; private set; }

        public int Keyframes { get; private set; }

        public void OnFrame(in VideoFrame frame) => Count++;

        public void OnEncoded(in EncodedVideoFrame frame)
        {
            Count++;
            if (frame.Keyframe)
            {
                Keyframes++;
            }
        }
    }
}
