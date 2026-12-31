using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

/// <summary>What one side of a run logged, and what it says about the session.</summary>
internal sealed partial class PeerLog
{
    private readonly List<string> _lines = [];
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _ready = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    /// <summary>Completes when the tool is in its room, or has ended without getting there.</summary>
    public Task Ready => _ready.Task;

    /// <summary>The A/V offset and latency a receiver measured at the end; null when it measured none.</summary>
    public Measurement? Measured =>
        Last(MeasurementLine) is { } m
            ? new Measurement(
                Number(m, "mean"),
                Number(m, "least"),
                Number(m, "most"),
                (int)Number(m, "pairs"),
                Number(m, "latency"),
                Number(m, "quickest"),
                (int)Number(m, "frames"),
                m.Groups["alpha"].Success ? (int)Number(m, "alpha") : 0
            )
            : null;

    /// <summary>The address the media last went over; null before a connection.</summary>
    public IPAddress? LocalAddress =>
        Last(ConnectedLine) is { } line ? IPAddress.Parse(line.Groups["address"].Value) : null;

    /// <summary>What the process used once the stream ran; null when it ended before.</summary>
    public string? Cost =>
        Array.Find(Lines, static l => l.StartsWith("process after", StringComparison.Ordinal));

    /// <summary>The slowest frame from capture to output once the stream ran, and when; null without one.</summary>
    public string? Slowest => Last(SlowestFrame)?.Groups["most"].Value;

    /// <summary>Warnings and errors, less the logger's timestamps.</summary>
    public IReadOnlyList<string> Complaints =>
        [.. Lines.Where(static l => ComplaintLine.IsMatch(l)).Distinct(StringComparer.Ordinal)];

    private string[] Lines
    {
        get
        {
            lock (_gate)
            {
                return [.. _lines];
            }
        }
    }

    [GeneratedRegex(
        @"Connected over \[?(?<address>[0-9a-f.:]+?)\]?:\d+ ->",
        RegexOptions.ExplicitCapture,
        1000
    )]
    private static partial Regex ConnectedLine { get; }

    [GeneratedRegex(
        @"A/V offset (?<mean>-?[\d.]+) ms \((?<least>-?[\d.]+) to (?<most>-?[\d.]+)\) over (?<pairs>\d+) clicks; latency (?<latency>-?[\d.]+) ms \((?<quickest>-?[\d.]+) to -?[\d.]+\) over (?<frames>\d+) frames(.*, (?<alpha>\d+) with their alpha)?",
        RegexOptions.ExplicitCapture,
        1000
    )]
    private static partial Regex MeasurementLine { get; }

    [GeneratedRegex(
        @"^\S+ (warn|fail|crit): |^Unhandled|^streamtransport: ",
        RegexOptions.ExplicitCapture,
        1000
    )]
    private static partial Regex ComplaintLine { get; }

    [GeneratedRegex(
        @"^counter streamtransport\.video\.timing\.end_to_end\{.*; after .* most (?<most>.*) of \d+$",
        RegexOptions.ExplicitCapture,
        1000
    )]
    private static partial Regex SlowestFrame { get; }

    [GeneratedRegex(@" mean (?<mean>[\d.E-]+) ", RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex MeanValue { get; }

    [GeneratedRegex(@"\x1b\[[0-9;]*m", RegexOptions.None, 1000)]
    private static partial Regex Colour { get; }

    /// <summary>Follows a process until it ends, or for as long as given.</summary>
    public async Task FollowAsync(Process process, TimeSpan limit, string file)
    {
        using CancellationTokenSource overrun = new(limit, TimeProvider.System);
        Task output = ReadAsync(process.StandardOutput);
        Task errors = ReadAsync(process.StandardError);
        try
        {
            await process.WaitForExitAsync(overrun.Token);
            await Task.WhenAll(output, errors);
            if (process.ExitCode != 0)
            {
                Add($"streamtransport: the tool ended with exit code {process.ExitCode}.");
            }
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Add("streamtransport: the tool did not end in time and was killed.");
        }

        _ready.TrySetResult();
        await File.WriteAllLinesAsync(file, Lines);
    }

    /// <summary>Whether a line holds a text.</summary>
    public bool Says(string text) => Lines.Any(l => l.Contains(text, StringComparison.Ordinal));

    /// <summary>A counter's total over the series whose labels hold a text; 0 when it never counted.</summary>
    public double Counter(string name, string labels = "") =>
        Lines
            .Where(l =>
                l.StartsWith($"counter {name}{{", StringComparison.Ordinal)
                && l.Contains(labels, StringComparison.Ordinal)
            )
            .Sum(static l =>
                double.TryParse(
                    l[(l.LastIndexOf('}') + 1)..],
                    CultureInfo.InvariantCulture,
                    out double value
                )
                    ? value
                    : 0
            );

    /// <summary>A histogram's mean; 0 when nothing was recorded.</summary>
    public double Mean(string name) =>
        Lines.FirstOrDefault(l => l.StartsWith($"counter {name}{{", StringComparison.Ordinal))
            is { } line
        && MeanValue.Match(line) is { Success: true } mean
            ? Number(mean, "mean")
            : 0;

    private static double Number(Match match, string group) =>
        double.Parse(match.Groups[group].ValueSpan, CultureInfo.InvariantCulture);

    private Match? Last(Regex line) =>
        Lines.Select(l => line.Match(l)).LastOrDefault(static m => m.Success);

    private async Task ReadAsync(StreamReader reader)
    {
        while (await reader.ReadLineAsync() is { } line)
        {
            Add(Colour.Replace(line, string.Empty));
        }
    }

    private void Add(string line)
    {
        lock (_gate)
        {
            _lines.Add(line);
        }

        if (line.Contains(" in room ", StringComparison.Ordinal))
        {
            _ready.TrySetResult();
        }
    }
}

/// <summary>What the receiver measured of the test signal, in milliseconds.</summary>
internal sealed record Measurement(
    double MeanOffset,
    double LeastOffset,
    double MostOffset,
    int Clicks,
    double MeanLatency,
    double LeastLatency,
    int Frames,
    int WithAlpha
);
