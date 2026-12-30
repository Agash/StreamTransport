namespace Agash.StreamTransport.Codecs.FFmpeg.Tests;

// Every alpha and luma value, in rows whose length leaves a rest after the vectors.
[TestClass]
public sealed class AlphaRowsTests
{
    private const int Length = 256 + 7;

    private static byte[] Values { get; } =
    [.. Enumerable.Range(0, Length).Select(static i => (byte)i)];

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ToLuma_Row_MatchesEachValue(bool full)
    {
        byte[] expected = [.. Values.Select(a => AlphaRows.ToLuma(a, full))];
        byte[] pixels = [.. Values.SelectMany(static a => new byte[] { 1, 2, 3, a })];
        byte[] fromAlpha = new byte[Length];
        byte[] fromPixels = new byte[Length];

        AlphaRows.ToLuma(Values, fromAlpha, full);
        AlphaRows.ToLumaFromPixels(pixels, fromPixels, full);

        CollectionAssert.AreEqual(expected, fromAlpha);
        CollectionAssert.AreEqual(expected, fromPixels);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void FromLuma_Row_MatchesEachValue(bool full)
    {
        byte[] expected = [.. Values.Select(l => AlphaRows.FromLuma(l, full))];
        byte[] colour = [.. Values.SelectMany(static c => new byte[] { c, 2, 3, 99 })];
        byte[] alpha = new byte[Length];
        byte[] pixels = new byte[4 * Length];

        AlphaRows.FromLuma(Values, alpha, full);
        AlphaRows.WithAlpha(colour, Values, pixels, full);

        CollectionAssert.AreEqual(expected, alpha);
        CollectionAssert.AreEqual(
            Values.SelectMany((c, i) => new byte[] { c, 2, 3, expected[i] }).ToArray(),
            pixels
        );
    }

    // The range the conversion is defined by: 16 is transparent and 235 opaque.
    [TestMethod]
    [DataRow(0, 16)]
    [DataRow(255, 235)]
    public void LimitedRange_EndsAreExact(int alpha, int luma)
    {
        Assert.AreEqual((byte)luma, AlphaRows.ToLuma((byte)alpha, full: false));
        Assert.AreEqual((byte)alpha, AlphaRows.FromLuma((byte)luma, full: false));
    }

    [TestMethod]
    public void Interleave_Rows_AlternatesThem()
    {
        byte[] v = [.. Values.Select(static u => (byte)~u)];
        byte[] pairs = new byte[2 * Length];

        AlphaRows.Interleave(Values, v, pairs);

        CollectionAssert.AreEqual(
            Values.SelectMany(static u => new[] { u, (byte)~u }).ToArray(),
            pairs
        );
    }
}
