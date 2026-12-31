namespace Agash.StreamTransport.Media.Tests;

[TestClass]
public sealed class StereoSamplesTests
{
    // Around the width of a vector, where whole ones end and single samples start.
    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(3)]
    [DataRow(4)]
    [DataRow(5)]
    [DataRow(480)]
    [DataRow(483)]
    public void SplitMixDouble_AnyLength_EachSampleInItsPlace(int frames)
    {
        float[] interleaved = [.. Enumerable.Range(0, frames * 2).Select(static i => (float)i)];
        float[] left = new float[frames];
        float[] right = new float[frames];
        float[] mono = new float[frames];
        float[] both = new float[frames * 2];

        StereoSamples.Split(interleaved, left, right);
        StereoSamples.Mix(interleaved, mono);
        StereoSamples.Double(left, both);

        Assert.AreSequenceEqual(Enumerable.Range(0, frames).Select(static i => 2f * i), left);
        Assert.AreSequenceEqual(
            Enumerable.Range(0, frames).Select(static i => (2f * i) + 1),
            right
        );
        Assert.AreSequenceEqual(
            Enumerable.Range(0, frames).Select(static i => (2f * i) + 0.5f),
            mono
        );
        Assert.AreSequenceEqual(left.SelectMany(static sample => new[] { sample, sample }), both);
    }

    [TestMethod]
    public void Split_FewerSamplesThanAsked_Throws() =>
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(static () =>
            StereoSamples.Split(new float[7], new float[4], new float[4])
        );
}
