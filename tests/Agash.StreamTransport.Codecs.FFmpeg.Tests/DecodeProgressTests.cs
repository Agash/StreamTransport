namespace Agash.StreamTransport.Codecs.FFmpeg.Tests;

[TestClass]
public sealed class DecodeProgressTests
{
    [TestMethod]
    [DataRow(0)]
    [DataRow(4)]
    public void SteadyDelay_IsNoStall(int delay)
    {
        DecodeProgress progress = new();
        for (int pts = 0; pts < 100; pts++)
        {
            progress.OnGiven(pts);
            if (pts >= delay)
            {
                progress.OnPicture(pts - delay);
            }

            Assert.IsFalse(progress.HasStalled(), $"Frame {pts}.");
        }
    }

    [TestMethod]
    public void NoMorePictures_StallsAtTheThirdFrame_AndAgainAfterThreeMore()
    {
        DecodeProgress progress = new();
        progress.OnGiven(0);
        progress.OnPicture(0);
        List<int> stalls = [];
        for (int pts = 1; pts <= 6; pts++)
        {
            progress.OnGiven(pts);
            if (progress.HasStalled())
            {
                stalls.Add(pts);
            }
        }

        Assert.AreSequenceEqual([3, 6], stalls);
    }

    [TestMethod]
    public void OneFrameWithoutAPicture_IsNoStall_OnceTheNextComes()
    {
        DecodeProgress progress = new();
        for (int pts = 0; pts < 30; pts++)
        {
            progress.OnGiven(pts);
            if (pts % 3 != 1)
            {
                progress.OnPicture(pts);
            }

            Assert.IsFalse(progress.HasStalled(), $"Frame {pts}.");
        }
    }
}
