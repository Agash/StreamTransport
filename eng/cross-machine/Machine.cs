using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>The machines, and the servers they meet through.</summary>
internal sealed record Fleet(
    string Relay,
    IReadOnlyDictionary<string, Machine> Machines,
    TurnAccess? Turn = null
)
{
    public static Fleet Read(string path) =>
        JsonSerializer.Deserialize(File.ReadAllText(path), FleetJson.Default.Fleet)
        ?? throw new FormatException($"{path} describes no machines.");
}

/// <summary>A TURN server for the relayed runs.</summary>
internal sealed record TurnAccess(string Url, string User, string Password);

/// <summary>One machine: the tool there, and how to reach it.</summary>
/// <param name="Tool">The command line tool's path on the machine.</param>
/// <param name="Ssh">Who and where for ssh; null for this machine.</param>
/// <param name="Prefix">What the tool is started through, or null.</param>
/// <param name="ReceivesItself">
/// Whether it also receives its own stream, which shows its receiver without its network.
/// </param>
/// <param name="Capture">A command writing a pcap of UDP to its output, with {seconds} for how long.</param>
internal sealed record Machine(
    string Tool,
    string? Ssh = null,
    string? Prefix = null,
    string? Capture = null,
    bool ReceivesItself = false
)
{
    /// <summary>Starts the tool.</summary>
    public Process Start(IEnumerable<string> arguments) =>
        Ssh is null
            ? Launch(Tool, arguments)
            : Remote($"{Prefix} {Tool} {string.Join(' ', arguments.Select(Quote))}");

    /// <summary>Where it is on the network; null for this machine.</summary>
    public string? Host => Ssh?[(Ssh.IndexOf('@', StringComparison.Ordinal) + 1)..];

    /// <summary>Starts capturing packets, when the machine can.</summary>
    public Process? StartCapture(int seconds) =>
        Capture is null || Ssh is null
            ? null
            : Remote(
                Capture.Replace(
                    "{seconds}",
                    seconds.ToString(CultureInfo.InvariantCulture),
                    StringComparison.Ordinal
                )
            );

    private static string Quote(string argument) => $"'{argument}'";

    private static Process Launch(string file, IEnumerable<string> arguments) =>
        Process.Start(
            new ProcessStartInfo(file, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            }
        ) ?? throw new InvalidOperationException($"{file} did not start.");

    // The connection stays open while the command runs, so the machine keeps the command and its rights.
    private Process Remote(string command) =>
        Launch("ssh", ["-n", "-o", "BatchMode=yes", Ssh!, command]);
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Fleet))]
internal sealed partial class FleetJson : JsonSerializerContext;
