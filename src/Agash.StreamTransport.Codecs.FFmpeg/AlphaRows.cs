using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>The row conversions between a picture's alpha and the luma a packed frame carries it in.</summary>
/// <remarks>
/// Alpha travels as the packed frame's luma, in the frame's range, as grey (a, a, a) does through the GPU
/// processors' matrix: 16 to 235 in a limited-range frame, 0 to 255 in a full-range one. A frame packed by one
/// processor then unpacks the same in any other.
/// </remarks>
internal static class AlphaRows
{
    private const int PixelBytes = 4;

    /// <summary>The luma an alpha value travels as.</summary>
    /// <param name="alpha">The alpha.</param>
    /// <param name="full">Whether the frame is full range.</param>
    /// <returns>The luma.</returns>
    public static byte ToLuma(byte alpha, bool full) =>
        full ? alpha : (byte)(16 + (((219 * alpha) + 127) / 255));

    /// <summary>The alpha a luma value carries.</summary>
    /// <param name="luma">The luma.</param>
    /// <param name="full">Whether the frame is full range.</param>
    /// <returns>The alpha.</returns>
    public static byte FromLuma(byte luma, bool full) =>
        full ? luma : (byte)Math.Clamp((((luma - 16) * 255) + 109) / 219, 0, 255);

    /// <summary>Writes a row of alpha as luma.</summary>
    /// <param name="alpha">The alpha, a byte a pixel.</param>
    /// <param name="luma">Where the luma goes, as long as the alpha.</param>
    /// <param name="full">Whether the frame is full range.</param>
    public static void ToLuma(ReadOnlySpan<byte> alpha, Span<byte> luma, bool full)
    {
        if (full)
        {
            alpha.CopyTo(luma);
            return;
        }

        luma = luma[..alpha.Length];
        int x = 0;
        for (; x <= alpha.Length - Vector128<byte>.Count; x += Vector128<byte>.Count)
        {
            Limited(Vector128.Create(alpha[x..])).CopyTo(luma[x..]);
        }

        for (; x < alpha.Length; x++)
        {
            luma[x] = ToLuma(alpha[x], full);
        }
    }

    /// <summary>Writes the alpha of a row of BGRA or RGBA pixels as luma.</summary>
    /// <param name="pixels">The pixels, four bytes each with the alpha last.</param>
    /// <param name="luma">Where the luma goes, a byte a pixel.</param>
    /// <param name="full">Whether the frame is full range.</param>
    public static void ToLumaFromPixels(ReadOnlySpan<byte> pixels, Span<byte> luma, bool full)
    {
        // SAFETY: every bit pattern is a valid pixel, and the vectors load at any alignment.
        ReadOnlySpan<uint> from = unsafe(MemoryMarshal.Cast<byte, uint>(pixels));
        luma = luma[..from.Length];
        int x = 0;
        for (; x <= from.Length - Vector128<byte>.Count; x += Vector128<byte>.Count)
        {
            Vector128<ushort> low = Vector128.Narrow(
                Vector128.Create(from[x..]) >>> 24,
                Vector128.Create(from[(x + 4)..]) >>> 24
            );
            Vector128<ushort> high = Vector128.Narrow(
                Vector128.Create(from[(x + 8)..]) >>> 24,
                Vector128.Create(from[(x + 12)..]) >>> 24
            );
            Vector128<byte> alpha = Vector128.Narrow(low, high);
            (full ? alpha : Limited(alpha)).CopyTo(luma[x..]);
        }

        for (; x < from.Length; x++)
        {
            luma[x] = ToLuma(pixels[(PixelBytes * x) + 3], full);
        }
    }

    /// <summary>Reads a row of alpha back from luma.</summary>
    /// <param name="luma">The luma.</param>
    /// <param name="alpha">Where the alpha goes, a byte a pixel.</param>
    /// <param name="full">Whether the frame is full range.</param>
    public static void FromLuma(ReadOnlySpan<byte> luma, Span<byte> alpha, bool full)
    {
        if (full)
        {
            luma.CopyTo(alpha);
            return;
        }

        alpha = alpha[..luma.Length];
        int x = 0;
        for (; x <= luma.Length - Vector128<byte>.Count; x += Vector128<byte>.Count)
        {
            Unlimited(Vector128.Create(luma[x..])).CopyTo(alpha[x..]);
        }

        for (; x < luma.Length; x++)
        {
            alpha[x] = FromLuma(luma[x], full);
        }
    }

    /// <summary>Writes a row's colour with the alpha its luma carries, as BGRA or RGBA.</summary>
    /// <param name="colour">The colour, four bytes a pixel; its alpha is not read.</param>
    /// <param name="luma">The luma that carries the alpha, a byte a pixel.</param>
    /// <param name="pixels">Where the pixels go.</param>
    /// <param name="full">Whether the frame is full range.</param>
    public static void WithAlpha(
        ReadOnlySpan<byte> colour,
        ReadOnlySpan<byte> luma,
        Span<byte> pixels,
        bool full
    )
    {
        // SAFETY: every bit pattern is a valid pixel, and the vectors load at any alignment.
        ReadOnlySpan<uint> from = unsafe(MemoryMarshal.Cast<byte, uint>(colour))[..luma.Length];
        Span<uint> to = unsafe(MemoryMarshal.Cast<byte, uint>(pixels))[..luma.Length];
        var colourOnly = Vector128.Create(0x00FF_FFFFu);
        int x = 0;
        for (; x <= luma.Length - Vector128<byte>.Count; x += Vector128<byte>.Count)
        {
            Vector128<byte> row = Vector128.Create(luma[x..]);
            (Vector128<ushort> low, Vector128<ushort> high) = Vector128.Widen(
                full ? row : Unlimited(row)
            );
            (Vector128<uint> a, Vector128<uint> b) = Vector128.Widen(low);
            (Vector128<uint> c, Vector128<uint> d) = Vector128.Widen(high);
            ((Vector128.Create(from[x..]) & colourOnly) | (a << 24)).CopyTo(to[x..]);
            ((Vector128.Create(from[(x + 4)..]) & colourOnly) | (b << 24)).CopyTo(to[(x + 4)..]);
            ((Vector128.Create(from[(x + 8)..]) & colourOnly) | (c << 24)).CopyTo(to[(x + 8)..]);
            ((Vector128.Create(from[(x + 12)..]) & colourOnly) | (d << 24)).CopyTo(to[(x + 12)..]);
        }

        for (; x < luma.Length; x++)
        {
            colour.Slice(PixelBytes * x, PixelBytes).CopyTo(pixels[(PixelBytes * x)..]);
            pixels[(PixelBytes * x) + 3] = FromLuma(luma[x], full);
        }
    }

    /// <summary>Lays two chroma rows out as one of pairs.</summary>
    /// <param name="u">The first of each pair.</param>
    /// <param name="v">The second of each pair, as many.</param>
    /// <param name="pairs">Where the pairs go.</param>
    public static void Interleave(ReadOnlySpan<byte> u, ReadOnlySpan<byte> v, Span<byte> pairs)
    {
        v = v[..u.Length];
        pairs = pairs[..(2 * u.Length)];
        int x = 0;
        for (; x <= u.Length - Vector128<byte>.Count; x += Vector128<byte>.Count)
        {
            (Vector128<ushort> uLow, Vector128<ushort> uHigh) = Vector128.Widen(
                Vector128.Create(u[x..])
            );
            (Vector128<ushort> vLow, Vector128<ushort> vHigh) = Vector128.Widen(
                Vector128.Create(v[x..])
            );
            (uLow | (vLow << 8)).AsByte().CopyTo(pairs[(2 * x)..]);
            (uHigh | (vHigh << 8)).AsByte().CopyTo(pairs[((2 * x) + 16)..]);
        }

        for (; x < u.Length; x++)
        {
            pairs[2 * x] = u[x];
            pairs[(2 * x) + 1] = v[x];
        }
    }

    // 16 + (219 a + 127) / 255. For n below 65535, n / 255 is (n + 1 + (n >> 8)) >> 8.
    private static Vector128<byte> Limited(Vector128<byte> alpha)
    {
        (Vector128<ushort> low, Vector128<ushort> high) = Vector128.Widen(alpha);
        return Vector128.Narrow(Scale(low), Scale(high)) + Vector128.Create((byte)16);

        static Vector128<ushort> Scale(Vector128<ushort> value)
        {
            Vector128<ushort> n = (value * (ushort)219) + Vector128.Create((ushort)127);
            return (n + Vector128<ushort>.One + (n >>> 8)) >>> 8;
        }
    }

    // (255 (l - 16) + 109) / 219 for l from 16 to 235. With l' = l - 16 that is l' + (36 l' + 109) / 219, and for
    // the numerators that occur, up to 7993, n / 219 is (n * 9577) >> 21.
    private static Vector128<byte> Unlimited(Vector128<byte> luma)
    {
        Vector128<byte> above = Vector128.Min(
            Vector128.Max(luma, Vector128.Create((byte)16)) - Vector128.Create((byte)16),
            Vector128.Create((byte)219)
        );
        (Vector128<ushort> low, Vector128<ushort> high) = Vector128.Widen(above);
        return above + Vector128.Narrow(Divide(low), Divide(high));

        static Vector128<ushort> Divide(Vector128<ushort> value)
        {
            Vector128<ushort> n = (value * (ushort)36) + Vector128.Create((ushort)109);
            (Vector128<uint> a, Vector128<uint> b) = Vector128.Widen(n);
            return Vector128.Narrow((a * 9577u) >>> 21, (b * 9577u) >>> 21);
        }
    }
}
