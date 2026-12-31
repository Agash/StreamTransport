using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>The machines, and the servers they meet through.</summary>
/// <param name="Relay">The signaling relay.</param>
/// <param name="Machines">The machines by name.</param>
/// <param name="Turn">The TURN server, or null for no relayed runs.</param>
/// <param name="AddressPrefix">The network's IPv6 /64, such as 2001:db8:0:1:, or null for no runs that change addresses.</param>
/// <param name="SpareAddress">This machine's address on the connection that stays when the other is cut.</param>
internal sealed record Fleet(
    string Relay,
    IReadOnlyDictionary<string, Machine> Machines,
    TurnAccess? Turn = null,
    string? AddressPrefix = null,
    string? SpareAddress = null
)
{
    /// <summary>The same fleet, reached over the connection that stays.</summary>
    /// <returns>The fleet. Its machines capture nothing, as that would fill the connection.</returns>
    public Fleet OverSpare() =>
        this with
        {
            Machines = Machines.ToDictionary(
                static m => m.Key,
                m => m.Value with { SshFrom = SpareAddress, Capture = null },
                StringComparer.Ordinal
            ),
        };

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
/// <param name="AddAddress">
/// A command giving the machine another IPv6 {address}, which expires by itself should the run not remove it.
/// </param>
/// <param name="RemoveAddress">A command taking the {address} away again.</param>
/// <param name="CutLink">A command cutting the better of the machine's two connections, which comes back by itself.</param>
/// <param name="SshFrom">The local address ssh connects from, or null for any.</param>
internal sealed record Machine(
    string Tool,
    string? Ssh = null,
    string? Prefix = null,
    string? Capture = null,
    bool ReceivesItself = false,
    string? AddAddress = null,
    string? RemoveAddress = null,
    string? CutLink = null,
    string? SshFrom = null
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

    /// <summary>Gives the machine another address, or takes it away.</summary>
    /// <param name="command">One of the machine's two commands for it.</param>
    /// <param name="address">The address.</param>
    /// <returns>A task that completes once the machine has run it.</returns>
    /// <exception cref="InvalidOperationException">The command failed.</exception>
    public Task ChangeAddressAsync(string command, string address) =>
        ChangeAsync(command.Replace("{address}", address, StringComparison.Ordinal));

    /// <summary>Runs a command that changes the machine's network.</summary>
    /// <param name="line">The command.</param>
    /// <returns>A task that completes once the machine has run it.</returns>
    /// <exception cref="InvalidOperationException">The command failed.</exception>
    public async Task ChangeAsync(string line)
    {
        using Process change = Ssh is null
            ? Launch("pwsh", ["-NoProfile", "-Command", line])
            : Remote(line);
        string error = await change.StandardError.ReadToEndAsync();
        await change.WaitForExitAsync();
        if (change.ExitCode != 0)
        {
            throw new InvalidOperationException($"'{line}' failed: {error}");
        }
    }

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
        Launch(
            "ssh",
            [
                "-n",
                "-o",
                "BatchMode=yes",
                .. SshFrom is { } from ? (string[])["-b", from] : [],
                Ssh!,
                command,
            ]
        );
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Fleet))]
internal sealed partial class FleetJson : JsonSerializerContext;
