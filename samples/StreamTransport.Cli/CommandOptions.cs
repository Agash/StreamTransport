using System.Globalization;
using Agash.StreamTransport.Media;

namespace StreamTransport.Cli;

/// <summary>The command line's options, <c>--name value</c>, with the few flags that take no value.</summary>
internal sealed class CommandOptions
{
    private readonly Dictionary<string, string?> _values = [with(StringComparer.Ordinal)];
    private readonly HashSet<string> _read = [with(StringComparer.Ordinal)];

    private CommandOptions() { }

    /// <summary>Reads the options.</summary>
    /// <param name="args">The arguments that hold them.</param>
    /// <returns>The options.</returns>
    /// <exception cref="FormatException">An argument is no option, or lacks its value.</exception>
    public static CommandOptions Read(ReadOnlySpan<string> args)
    {
        CommandOptions options = new();
        for (int i = 0; i < args.Length; i++)
        {
            string key = args[i];
            if (!key.StartsWith("--", StringComparison.Ordinal))
            {
                throw new FormatException($"Unexpected '{key}'.");
            }

            bool flag = key is "--verbose" or "--measure" or "--insecure" or "--counters";
            if (!flag && i + 1 == args.Length)
            {
                throw new FormatException($"{key} needs a value.");
            }

            options._values[key[2..]] = flag ? null : args[++i];
        }

        return options;
    }

    /// <summary>Ends the reading: an option no one read is misspelled, or means nothing to the command.</summary>
    /// <typeparam name="T">The command's type.</typeparam>
    /// <param name="command">What was read.</param>
    /// <returns>The same.</returns>
    /// <exception cref="FormatException">An option was not read.</exception>
    public T Complete<T>(T command)
    {
        string[] unread =
        [
            .. _values.Keys.Where(key => !_read.Contains(key)).Select(static k => "--" + k),
        ];
        return unread is []
            ? command
            : throw new FormatException($"This command does not take {string.Join(", ", unread)}.");
    }

    /// <summary>Whether a flag is given.</summary>
    /// <param name="key">Its name.</param>
    /// <returns>Whether it is.</returns>
    public bool Has(string key)
    {
        _ = _read.Add(key);
        return _values.ContainsKey(key);
    }

    /// <summary>A value as given.</summary>
    /// <param name="key">The option's name.</param>
    /// <returns>The value, or null when it is not given.</returns>
    public string? Text(string key) => Has(key) ? _values[key] : null;

    /// <summary>A value that names one of a fixed set, in any case.</summary>
    /// <param name="key">The option's name.</param>
    /// <returns>The value in lower case, or null.</returns>
    public string? Choice(string key) => Text(key)?.ToLowerInvariant();

    /// <summary>A URL.</summary>
    /// <param name="key">The option's name.</param>
    /// <returns>The URL, or null.</returns>
    public Uri? Address(string key)
    {
        if (Text(key) is not { } text)
        {
            return null;
        }

        return Uri.TryCreate(text, UriKind.Absolute, out Uri? url)
            ? url
            : throw new FormatException($"--{key} takes a URL, not '{text}'.");
    }

    /// <summary>On or off.</summary>
    /// <param name="key">The option's name.</param>
    /// <returns>The value, or null.</returns>
    public bool? Switch(string key) =>
        Choice(key) switch
        {
            null => null,
            "on" => true,
            "off" => false,
            var other => throw new FormatException($"--{key} is on or off, not '{other}'."),
        };

    /// <summary>A number.</summary>
    /// <param name="key">The option's name.</param>
    /// <returns>The number, or null.</returns>
    public double? Number(string key) => Text(key) is { } text ? ToNumber(key, text) : null;

    /// <summary>A range of times in milliseconds, such as <c>0-100</c>.</summary>
    /// <param name="key">The option's name.</param>
    /// <returns>Both ends, or null.</returns>
    public (TimeSpan Least, TimeSpan Most)? Times(string key)
    {
        if (Text(key) is not { } text)
        {
            return null;
        }

        return text.Split('-') is [string least, string most]
            ? (
                TimeSpan.FromMilliseconds(ToNumber(key, least)),
                TimeSpan.FromMilliseconds(ToNumber(key, most))
            )
            : throw new FormatException($"--{key} takes two times, such as 0-100.");
    }

    /// <summary>A size, such as <c>1280x720</c>.</summary>
    /// <param name="key">The option's name.</param>
    /// <returns>The size, or null.</returns>
    public VideoSize? Size(string key)
    {
        if (Text(key) is not { } text)
        {
            return null;
        }

        return
            text.Split('x') is [string width, string height]
            && int.TryParse(width, CultureInfo.InvariantCulture, out int across)
            && int.TryParse(height, CultureInfo.InvariantCulture, out int down)
            ? new VideoSize(across, down)
            : throw new FormatException($"--{key} takes a size such as 1280x720, not '{text}'.");
    }

    /// <summary>One of an enumeration's values, by its name in any case.</summary>
    /// <typeparam name="T">The enumeration.</typeparam>
    /// <param name="key">The option's name.</param>
    /// <returns>The value, or null.</returns>
    public T? Named<T>(string key)
        where T : struct, Enum
    {
        if (Text(key) is not { } text)
        {
            return null;
        }

        return Enum.TryParse(text, ignoreCase: true, out T value) && Enum.IsDefined(value)
            ? value
            : throw new FormatException($"--{key} does not know '{text}'.");
    }

    /// <summary>A video codec.</summary>
    /// <param name="key">The option's name.</param>
    /// <returns>The codec, or null.</returns>
    public VideoCodecId? Codec(string key) =>
        Choice(key) switch
        {
            null => null,
            "h264" => VideoCodecId.H264,
            "h265" or "hevc" => VideoCodecId.H265,
            "av1" => VideoCodecId.AV1,
            var other => throw new FormatException($"--{key} does not know '{other}'."),
        };

    private static double ToNumber(string key, string text) =>
        double.TryParse(text, CultureInfo.InvariantCulture, out double number)
            ? number
            : throw new FormatException($"--{key} takes a number, not '{text}'.");
}
