using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.TestSignal;

/// <summary>
/// A generated video and audio signal for measuring a link: once a second, on the same media-clock
/// instant, the video shows a white square and the audio a 1 kHz click. Every frame also carries the wall
/// time it was made in a barcode along its top, so a receiver whose clock is synchronised (NTP on a LAN)
/// reads end-to-end latency off the picture. <see cref="TestSignalAnalyzer"/> reads both.
/// </summary>
/// <remarks>
/// Video and audio are computed from one origin: a frame's or a sample's capture time decides what it
/// shows, so the flash and the click are aligned exactly at the source and any offset a receiver sees was
/// added on the way.
/// </remarks>
[SuppressMessage(
    "Security",
    "CA5394",
    Justification = "Random grain makes the picture hard to compress; it protects nothing."
)]
public sealed class TestSignalGenerator
{
    /// <summary>The bits of wall time in the barcode: milliseconds since the Unix epoch, modulo 2^40.</summary>
    public const int BarcodeBits = 40;

    /// <summary>The click's frequency.</summary>
    public const double ClickHertz = 1000;

    /// <summary>The click's length.</summary>
    public static readonly TimeSpan ClickLength = TimeSpan.FromMilliseconds(40);

    // The background's luma: the one level nothing drawn over it uses, so BGRA can make it transparent.
    private const byte Background = 48;

    // Each video-range luma level as a whole BGRA pixel: full-range grey in B, G and R, and opaque
    // except the background's level, so a row is one lookup and one store per pixel.
    private static readonly uint[] _bgra = BuildBgra();

    // Grey levels a few steps around the middle: a coarse encoding smooths them away and a fine one spends all it is
    // given on them.
    private static readonly byte[] _grain = BuildGrain();

    /// <summary>Initializes a new instance of the <see cref="TestSignalGenerator"/> class: a generator on a clock.</summary>
    /// <param name="timeProvider">The clock; the system's when null.</param>
    public TestSignalGenerator(TimeProvider? timeProvider = null)
    {
        TimeProvider = timeProvider ?? TimeProvider.System;
        Clock = new MediaClock(TimeProvider);

        // Flashes and clicks fall on whole wall-clock seconds, so a camera drawing the same pattern on
        // its own clock (a virtual camera fed on another machine) lines up with this signal's audio.
        MediaTime now = Clock.Now;
        DateTimeOffset wall = TimeProvider.GetUtcNow();
        DateTimeOffset second = new(
            wall.Ticks - (wall.Ticks % TimeSpan.TicksPerSecond),
            TimeSpan.Zero
        );
        Origin = now - (wall - second);
        WallOrigin = second;
    }

    /// <summary>Gets the clock the signal runs on.</summary>
    public TimeProvider TimeProvider { get; }

    /// <summary>Gets the media clock over it.</summary>
    public MediaClock Clock { get; }

    /// <summary>Gets the media time of the whole wall-clock second the signal started in; flashes fall on whole seconds after it.</summary>
    public MediaTime Origin { get; }

    /// <summary>Gets the wall time at <see cref="Origin"/>.</summary>
    public DateTimeOffset WallOrigin { get; }

    /// <summary>Fills interleaved float samples: silence, and the click at each whole second.</summary>
    /// <param name="samples">Interleaved samples, <paramref name="channels"/> per frame.</param>
    /// <param name="channels">Channels.</param>
    /// <param name="sampleRate">Samples per second.</param>
    /// <param name="firstSample">The first sample's index counted from <see cref="Origin"/>.</param>
    public static void Fill(Span<float> samples, int channels, int sampleRate, long firstSample)
    {
        long clickSamples = (long)(ClickLength.TotalSeconds * sampleRate);
        for (int i = 0; i < samples.Length / channels; i++)
        {
            long n = firstSample + i;
            long into = n % sampleRate;
            float value =
                into < clickSamples
                    ? (float)(0.5 * Math.Sin(2 * Math.PI * ClickHertz * into / sampleRate))
                    : 0f;
            samples.Slice(i * channels, channels).Fill(value);
        }
    }

    /// <summary>Reads the wall time a received picture's barcode carries.</summary>
    /// <param name="luma">The luma plane.</param>
    /// <param name="stride">Its row pitch.</param>
    /// <param name="size">The picture size.</param>
    /// <param name="near">A wall time near the one sent, to restore the bits above the barcode's.</param>
    /// <param name="sent">The wall time, when the picture carries a barcode.</param>
    /// <returns>
    /// Whether every cell of the barcode is clearly black or white; a picture of something else, or one
    /// scaled or cropped out of shape, carries none.
    /// </returns>
    public static bool TryReadBarcode(
        ReadOnlySpan<byte> luma,
        int stride,
        VideoSize size,
        DateTimeOffset near,
        out DateTimeOffset sent
    ) => TryReadBarcode(luma, stride, 1, size, near, out sent);

    /// <summary>
    /// Whether a received BGRA picture still has the alpha <see cref="DrawBgra"/> gave it: the barcode
    /// opaque, and the background below it transparent.
    /// </summary>
    /// <param name="pixels">The picture.</param>
    /// <param name="stride">Its row pitch in bytes.</param>
    /// <param name="size">The picture size.</param>
    /// <returns>Whether every sampled pixel has its alpha, give or take what a codec changes.</returns>
    public static bool HasAlpha(ReadOnlySpan<byte> pixels, int stride, VideoSize size)
    {
        const int Tolerance = 32;
        ReadOnlySpan<byte> opaque = pixels[(Math.Max(1, size.Height / 48) / 2 * stride)..];
        ReadOnlySpan<byte> clear = pixels[(size.Height / 8 * stride)..];
        for (int x = size.Width / BarcodeBits / 2; x < size.Width * 15 / 16; x += 16)
        {
            if (opaque[(x * 4) + 3] < 255 - Tolerance || clear[(x * 4) + 3] > Tolerance)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether a frame is the one that flashes for a second: the first from half a frame before it on.</summary>
    /// <param name="previous">The capture time of the frame before it.</param>
    /// <param name="time">Its own.</param>
    /// <param name="duration">How long a frame shows.</param>
    /// <returns>Whether it flashes.</returns>
    /// <remarks>
    /// With frames on time that is the frame nearest the second, at most half a frame from the click either way, so the
    /// offset a receiver measures carries no bias from where frames fall. Every second has its flash however unevenly
    /// the frames come.
    /// </remarks>
    public bool IsFlash(MediaTime previous, MediaTime time, TimeSpan duration)
    {
        TimeSpan start = Origin - MediaTime.Zero - (duration / 2);
        return SecondOf(previous) != SecondOf(time);

        long SecondOf(MediaTime at) => (long)Math.Floor((at - MediaTime.Zero - start).TotalSeconds);
    }

    /// <summary>The wall time a capture time corresponds to.</summary>
    /// <param name="time">A media time of this signal.</param>
    /// <returns>The wall time.</returns>
    public DateTimeOffset WallTime(MediaTime time) => WallOrigin + (time - Origin);

    /// <summary>Draws one NV12 picture.</summary>
    /// <param name="luma">The luma plane, <paramref name="size"/>.Width per row.</param>
    /// <param name="chroma">The interleaved chroma plane.</param>
    /// <param name="size">The picture size.</param>
    /// <param name="time">The frame's capture time.</param>
    /// <param name="flash">Whether it flashes, as <see cref="IsFlash"/> tells.</param>
    /// <param name="grain">
    /// Whether the lowest quarter shows film grain, new in every picture. An encoder then uses the whole rate it is
    /// given, as it does for a game or a camera; without it the picture takes a few hundred kbit/s.
    /// </param>
    public void Draw(
        Span<byte> luma,
        Span<byte> chroma,
        VideoSize size,
        MediaTime time,
        bool flash,
        bool grain = false
    )
    {
        int w = size.Width;
        int h = size.Height;
        luma[..(w * h)].Fill(Background);
        chroma[..(w * (h / 2))].Fill(128);

        // A bar sweeping across once a second shows motion.
        double phase = (((time - Origin).TotalSeconds % 1) + 1) % 1;
        int bar = (int)(phase * (w - (w / 16)));
        for (int y = h / 4; y < h; y++)
        {
            luma.Slice((y * w) + bar, w / 16).Fill(150);
        }

        if (flash)
        {
            for (int y = h / 4; y < h * 3 / 4; y++)
            {
                luma.Slice((y * w) + (w / 4), w / 2).Fill(235);
            }
        }

        if (grain)
        {
            Random offsets = new(unchecked((int)(time.Nanoseconds / 1000)));
            for (int y = h * 3 / 4; y < h; y++)
            {
                _grain.AsSpan(offsets.Next(_grain.Length - w), w).CopyTo(luma[(y * w)..]);
            }
        }

        WriteBarcode(luma, size, (ulong)WallTime(time).ToUnixTimeMilliseconds());
    }

    /// <summary>
    /// Draws one BGRA picture with alpha, as an avatar source sends one: the NV12 picture's luma as grey,
    /// with the background transparent and the bar, flash and barcode opaque. The grey under the
    /// transparent background stays, so the picture reads the same with or without its alpha.
    /// </summary>
    /// <param name="pixels">The picture, <paramref name="stride"/> bytes per row.</param>
    /// <param name="stride">The row length in bytes, at least four per pixel.</param>
    /// <param name="scratch">An NV12 picture's worth of memory to draw into first.</param>
    /// <param name="size">The picture size.</param>
    /// <param name="time">The frame's capture time.</param>
    /// <param name="flash">Whether it flashes, as <see cref="IsFlash"/> tells.</param>
    /// <param name="grain">Whether the lowest quarter shows grain, as in <see cref="Draw"/>; it is opaque.</param>
    public void DrawBgra(
        Span<byte> pixels,
        int stride,
        Span<byte> scratch,
        VideoSize size,
        MediaTime time,
        bool flash,
        bool grain = false
    )
    {
        int w = size.Width;
        int h = size.Height;
        ArgumentOutOfRangeException.ThrowIfLessThan(stride, w * 4);
        Span<byte> luma = scratch[..(w * h)];
        Draw(luma, scratch[(w * h)..], size, time, flash, grain);
        ReadOnlySpan<uint> bgra = _bgra;
        for (int y = 0; y < h; y++)
        {
            ReadOnlySpan<byte> source = luma.Slice(y * w, w);

            // SAFETY: a pixel is four bytes of any value, and x64 and Arm64 write one at any address.
            Span<uint> row =
                unsafe(
                MemoryMarshal.Cast<byte, uint>(pixels.Slice(y * stride, w * 4))
            );
            for (int x = 0; x < source.Length; x++)
            {
                row[x] = bgra[source[x]];
            }
        }
    }

    // The same of any picture whose luma, or a grey picture's channel, is every step bytes.
    internal static bool TryReadBarcode(
        ReadOnlySpan<byte> luma,
        int stride,
        int step,
        VideoSize size,
        DateTimeOffset near,
        out DateTimeOffset sent
    )
    {
        sent = default;
        int cell = size.Width / BarcodeBits;
        int row = Math.Max(1, size.Height / 48) / 2;
        if (cell < 2 || luma.Length <= (row * stride) + (((BarcodeBits * cell) - 1) * step))
        {
            return false;
        }

        ulong bits = 0;
        for (int bit = 0; bit < BarcodeBits; bit++)
        {
            int sum = 0;
            int start = (bit * cell) + (cell / 4);
            for (int x = start; x < start + (cell / 2); x++)
            {
                sum += luma[(row * stride) + (x * step)];
            }

            // Cells are drawn at 16 and 235; anything near the middle is not a cell.
            int mean = sum / (cell / 2);
            if (mean is > 80 and < 170)
            {
                return false;
            }

            if (mean >= 170)
            {
                bits |= 1UL << (BarcodeBits - 1 - bit);
            }
        }

        // Restore the high bits from the receiver's own clock, choosing the closest candidate.
        const long Mask = (1L << BarcodeBits) - 1;
        long nearMs = near.ToUnixTimeMilliseconds();
        long candidate = (nearMs & ~Mask) | (long)bits;
        if (candidate - nearMs > Mask / 2)
        {
            candidate -= Mask + 1;
        }
        else if (nearMs - candidate > Mask / 2)
        {
            candidate += Mask + 1;
        }

        sent = DateTimeOffset.FromUnixTimeMilliseconds(candidate);
        return true;
    }

    private static byte[] BuildGrain()
    {
        Random random = new(1);
        byte[] grain = new byte[1 << 20];
        for (int i = 0; i < grain.Length; i++)
        {
            grain[i] = (byte)random.Next(100, 132);
        }

        return grain;
    }

    private static uint[] BuildBgra()
    {
        uint[] table = new uint[256];
        for (int i = 0; i < table.Length; i++)
        {
            uint grey = (uint)
                Math.Clamp(
                    (int)Math.Round((i - 16) * 255.0 / 219, MidpointRounding.ToEven),
                    0,
                    255
                );
            uint alpha = i == Background ? 0u : 255u;
            table[i] = grey | (grey << 8) | (grey << 16) | (alpha << 24);
        }

        return table;
    }

    private static void WriteBarcode(Span<byte> luma, VideoSize size, ulong milliseconds)
    {
        int w = size.Width;
        int cell = w / BarcodeBits;
        int rows = Math.Max(1, size.Height / 48);
        for (int bit = 0; bit < BarcodeBits; bit++)
        {
            byte value =
                ((milliseconds >> (BarcodeBits - 1 - bit)) & 1) != 0 ? (byte)235 : (byte)16;
            for (int y = 0; y < rows; y++)
            {
                luma.Slice((y * w) + (bit * cell), cell).Fill(value);
            }
        }
    }
}
