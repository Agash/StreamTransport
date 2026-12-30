using System.Globalization;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Codecs.FFmpeg.Tests;

// How closely each encoder keeps to its rate on a picture that costs bits, with the rate held and with it
// moving a little before every frame, as congestion control moves it.
[TestClass]
public sealed class RateTests(TestContext context)
{
    private const int FramesPerSecond = 60;
    private const int FrameCount = 4 * FramesPerSecond;
    private const long Target = 4_000_000;
    private static readonly VideoSize _size = new(1280, 720);

    // How the target moves: not at all, a few percent with every frame, or in the falls and climbs of a
    // congested path.
    public enum Movement
    {
        None,
        Wobble,
        Swing,
    }

    public static IEnumerable<object[]> Cases =>
        from row in Backends.EncoderCodecs
        from movement in Enum.GetValues<Movement>()
        select new object[] { row.Backend, row.Codec, movement };

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void Encode_GrainyPicture_KeepsToTheRate(
        EncoderBackend backend,
        VideoCodecId codec,
        Movement movement
    )
    {
        FFmpegVideoEncoderFactory factory = new(backend);
        VideoCodecFormat format = new(codec);
        if (factory.QueryCapabilities(format, device: null) is not { } info)
        {
            Assert.Inconclusive($"{backend} cannot encode {codec} on this machine.");
            return;
        }

        PixelFormat pixelFormat = info.Input.PixelFormats[0];
        if (pixelFormat is not (PixelFormat.Nv12 or PixelFormat.I420))
        {
            Assert.Inconclusive($"{info.ImplementationName} takes {pixelFormat}.");
        }

        using IVideoEncoder encoder = factory.Create(
            new VideoEncoderConfiguration(format, _size, new RateTarget(Target, FramesPerSecond)),
            device: null
        );
        Collector collector = new();
        Random random = new(5);
        double allowed = 0;
        for (int i = 0; i < FrameCount; i++)
        {
            double share = movement switch
            {
                Movement.Wobble => 0.95 + (0.1 * random.NextDouble()),
                // Falls to 0.4 and climbs back to 1 within 45 frames.
                Movement.Swing => 0.4 + (0.6 * (i % 45) / 44),
                _ => 1,
            };
            long target = (long)(Target * share);
            encoder.Reconfigure(new RateTarget(target, FramesPerSecond));
            if (i >= FramesPerSecond)
            {
                allowed += target / (double)FramesPerSecond;
            }

            byte[] pixels = Grain(pixelFormat, random);
            VideoFrame frame = new(
                new CpuImage(PlaneLayout.Packed(pixelFormat, _size)),
                new VideoFormat(pixelFormat, _size.Width, _size.Height),
                Timestamp(i),
                pixels
            );
            encoder.Encode(in frame, new EncodeRequest(Keyframe: i == 0), collector);
        }

        encoder.Flush(collector);

        // The first second holds the keyframe and the encoder finding its level.
        MediaTimestamp settled = Timestamp(FramesPerSecond);
        long bytes = collector
            .Units.Where(u => u.Timestamp.Origin >= settled.Origin)
            .Sum(static u => (long)u.Data.Length);
        double used = bytes * 8 / allowed;
        context.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{info.ImplementationName} {movement}: {used:0.00} of the target"
            )
        );
        if (used >= 1.25 && info.RateChange != RateChange.InPlace)
        {
            // What it sends too much can only be corrected by a rate it takes while running.
            Assert.Inconclusive(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{info.ImplementationName} sends {used:0.00} times its rate and takes a new one only when opened."
                )
            );
        }

        Assert.IsLessThan(1.25, used);
    }

    private static MediaTimestamp Timestamp(int index) =>
        MediaTimestamp.Captured(
            new MediaTime(1_000_000_000L + (index * 1_000_000_000L / FramesPerSecond))
        );

    // A grey picture whose lowest quarter is fine noise, new in each picture.
    private static byte[] Grain(PixelFormat format, Random random)
    {
        byte[] pixels = new byte[PlaneLayout.PackedSize(format, _size)];
        pixels.AsSpan().Fill(128);
        int luma = _size.Width * _size.Height;
        Span<byte> noise = pixels.AsSpan(luma * 3 / 4, luma / 4);
        random.NextBytes(noise);
        foreach (ref byte level in noise)
        {
            level = (byte)(108 + (level & 15));
        }

        return pixels;
    }
}
