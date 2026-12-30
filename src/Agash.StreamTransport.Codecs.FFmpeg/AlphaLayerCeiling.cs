using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// The lowest rate ceiling VideoToolbox's H.265 with an alpha layer works under, learned from the encoder.
/// </summary>
/// <remarks>
/// It refuses frames (OSStatus -12715) when its data rate limit leaves less than the smallest frame it codes.
/// Without a limit it goes many times over its average rate, so the limit stays, and is kept above that
/// frame. Apple documents neither, so the size is a guess that is raised whenever the encoder refuses: it
/// starts from what an Apple M4 on macOS 27.4 needed for a moving bar (1.7 kbit a frame at 360p, 4.2 at 1080p,
/// 6.7 at 4K), and other hardware, systems and pictures may need more. What was learned holds for every
/// encoder that shares this.
/// </remarks>
/// <param name="scale">How many times the starting guess the encoder needs.</param>
internal sealed class AlphaLayerCeiling(double scale = 1)
{
    // Beyond this the frame is refused for another reason than its size.
    private const double MostScale = 16;

    private readonly Lock _gate = new();

    /// <summary>Gets how many times the starting guess the encoder is taken to need.</summary>
    public double Scale
    {
        get
        {
            lock (_gate)
            {
                return field;
            }
        }
        private set;
    } = scale;

    /// <summary>The ceiling for a rate: the rate itself, unless the encoder needs more.</summary>
    /// <param name="rate">The rate asked for.</param>
    /// <param name="size">The picture size.</param>
    /// <returns>Bits per second.</returns>
    public long For(in RateTarget rate, VideoSize size) =>
        Math.Max(rate.BitsPerSecond, (long)(Scale * Guess(size, rate.FramesPerSecond)));

    /// <summary>The lowest an encoder's ceiling may be some time after a higher one.</summary>
    /// <param name="ceiling">The ceiling it had.</param>
    /// <param name="passed">How long ago, on the clock of its frames.</param>
    /// <returns>Bits per second.</returns>
    /// <remarks>
    /// The encoder plans a second of frames on its ceiling and refuses one when the ceiling falls faster than the plan
    /// allows, whatever it has sent. On an Apple M4 it took a fall of 2 % a frame at 60 fps and refused frames at 3 %;
    /// halving over two seconds is a third of that. The stream does not wait for it: what is sent follows the average.
    /// </remarks>
    public static long Fallen(long ceiling, TimeSpan passed) =>
        (long)(ceiling * Math.Pow(0.5, passed / TimeSpan.FromSeconds(2)));

    /// <summary>Raises what the encoder is taken to need, after it refused a frame.</summary>
    /// <param name="ceiling">The ceiling it refused the frame under.</param>
    /// <param name="size">The picture size.</param>
    /// <param name="framesPerSecond">The frame rate.</param>
    /// <returns>Whether a higher ceiling is worth trying.</returns>
    public bool TryRaise(long ceiling, VideoSize size, double framesPerSecond)
    {
        double needed = 2 * ceiling / Guess(size, framesPerSecond);
        if (needed > MostScale)
        {
            return false;
        }

        lock (_gate)
        {
            Scale = Math.Max(Scale, needed);
        }

        return true;
    }

    private static double Guess(VideoSize size, double framesPerSecond) =>
        (2_000 + (0.0015 * size.Width * size.Height))
        * (framesPerSecond > 0 ? framesPerSecond : 30);
}
