namespace Agash.StreamTransport.Media;

/// <summary>What a video input should deliver; each unset part is chosen for the input.</summary>
public sealed record VideoInputRequest
{
    /// <summary>Gets or initializes the frame size wanted; the largest the input has when null.</summary>
    public VideoSize? Size { get; init; }

    /// <summary>Gets or initializes the frame rate wanted; the highest at the chosen size when null.</summary>
    public double? FrameRate { get; init; }

    /// <summary>Gets or initializes the pixel format wanted; the input's cheapest to encode when null.</summary>
    public PixelFormat? PixelFormat { get; init; }

    /// <summary>The mode of <paramref name="modes"/> closest to this request, or null when there are none.</summary>
    /// <param name="modes">The modes an input offers.</param>
    /// <returns>The chosen mode.</returns>
    /// <remarks>
    /// The size nearest the requested one by area, or the largest; then the requested rate, or the
    /// highest; then the requested format, or the one cheapest to encode: NV12, the packed 4:2:2
    /// formats, then the rest.
    /// </remarks>
    public VideoInputMode? Choose(IEnumerable<VideoInputMode> modes)
    {
        ArgumentNullException.ThrowIfNull(modes);
        VideoInputMode? best = null;
        foreach (VideoInputMode mode in modes)
        {
            if (best is not { } current || Compare(mode, current) < 0)
            {
                best = mode;
            }
        }

        return best;
    }

    private static double Distance(double rate, double wanted) =>
        double.IsNaN(rate) ? double.PositiveInfinity : Math.Abs(rate - wanted);

    private static int Cost(PixelFormat format) =>
        format switch
        {
            Media.PixelFormat.Nv12 => 0,
            Media.PixelFormat.Yuy2 or Media.PixelFormat.Uyvy => 1,
            Media.PixelFormat.I420 => 2,
            _ => 3,
        };

    // Negative when a fits the request better than b.
    private int Compare(VideoInputMode a, VideoInputMode b)
    {
        long areaA = (long)a.Size.Width * a.Size.Height;
        long areaB = (long)b.Size.Width * b.Size.Height;
        int bySize = Size is { } size
            ? Math.Abs(areaA - ((long)size.Width * size.Height))
                .CompareTo(Math.Abs(areaB - ((long)size.Width * size.Height)))
            : areaB.CompareTo(areaA);
        if (bySize != 0)
        {
            return bySize;
        }

        // A mode of unknown rate sorts behind every stated one.
        double rateA = a.FrameRate ?? double.NaN;
        double rateB = b.FrameRate ?? double.NaN;
        int byRate = FrameRate is { } rate
            ? Distance(rateA, rate).CompareTo(Distance(rateB, rate))
            : (double.IsNaN(rateB) ? -1 : rateB).CompareTo(double.IsNaN(rateA) ? -1 : rateA);
        if (byRate != 0)
        {
            return byRate;
        }

        return PixelFormat is { } format
            ? (b.PixelFormat == format).CompareTo(a.PixelFormat == format)
            : Cost(a.PixelFormat).CompareTo(Cost(b.PixelFormat));
    }
}
