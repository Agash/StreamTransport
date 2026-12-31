using System.Runtime.Intrinsics;

namespace Agash.StreamTransport.Media;

// Stereo samples between the interleaved form frames carry (left, right, left, right) and one span per channel.
internal static class StereoSamples
{
    /// <summary>Takes interleaved samples apart.</summary>
    /// <param name="interleaved">The samples, two for each of <paramref name="left"/>.</param>
    /// <param name="left">Where the first channel goes.</param>
    /// <param name="right">Where the second goes, as many.</param>
    public static void Split(ReadOnlySpan<float> interleaved, Span<float> left, Span<float> right)
    {
        interleaved = interleaved[..(2 * left.Length)];
        right = right[..left.Length];
        int i = 0;
        for (; i <= left.Length - Vector128<float>.Count; i += Vector128<float>.Count)
        {
            (Vector128<float> first, Vector128<float> second) = Load(interleaved, i);
            first.CopyTo(left[i..]);
            second.CopyTo(right[i..]);
        }

        for (; i < left.Length; i++)
        {
            left[i] = interleaved[2 * i];
            right[i] = interleaved[(2 * i) + 1];
        }
    }

    /// <summary>Mixes interleaved samples down to one channel, their mean.</summary>
    /// <param name="interleaved">The samples, two for each of <paramref name="mono"/>.</param>
    /// <param name="mono">Where the mean goes.</param>
    public static void Mix(ReadOnlySpan<float> interleaved, Span<float> mono)
    {
        interleaved = interleaved[..(2 * mono.Length)];
        int i = 0;
        for (; i <= mono.Length - Vector128<float>.Count; i += Vector128<float>.Count)
        {
            (Vector128<float> first, Vector128<float> second) = Load(interleaved, i);
            ((first + second) * 0.5f).CopyTo(mono[i..]);
        }

        for (; i < mono.Length; i++)
        {
            mono[i] = (interleaved[2 * i] + interleaved[(2 * i) + 1]) * 0.5f;
        }
    }

    /// <summary>Puts one channel on both.</summary>
    /// <param name="mono">The samples.</param>
    /// <param name="interleaved">Where they go, two for each.</param>
    public static void Double(ReadOnlySpan<float> mono, Span<float> interleaved)
    {
        interleaved = interleaved[..(2 * mono.Length)];
        int i = 0;
        for (; i <= mono.Length - Vector128<float>.Count; i += Vector128<float>.Count)
        {
            var samples = Vector128.Create(mono[i..]);
            (Vector128<float> low, Vector128<float> high) = Vector128.Zip(samples, samples);
            low.CopyTo(interleaved[(2 * i)..]);
            high.CopyTo(interleaved[((2 * i) + Vector128<float>.Count)..]);
        }

        for (; i < mono.Length; i++)
        {
            interleaved[(2 * i)..((2 * i) + 2)].Fill(mono[i]);
        }
    }

    private static (Vector128<float> First, Vector128<float> Second) Load(
        ReadOnlySpan<float> interleaved,
        int at
    ) =>
        Vector128.Unzip(
            Vector128.Create(interleaved[(2 * at)..]),
            Vector128.Create(interleaved[((2 * at) + Vector128<float>.Count)..])
        );
}
