using System.Globalization;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>Orders device nodes by their number, video2 before video10.</summary>
internal sealed class V4l2NodeOrder : IComparer<string>
{
    /// <summary>Gets the order.</summary>
    public static V4l2NodeOrder Instance { get; } = new();

    /// <inheritdoc/>
    public int Compare(string? x, string? y) => Number(x).CompareTo(Number(y));

    private static int Number(string? path) =>
        int.TryParse(
            (Path.GetFileName(path) ?? string.Empty).AsSpan("video".Length),
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out int n
        )
            ? n
            : int.MaxValue;
}
