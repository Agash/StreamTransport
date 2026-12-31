using System.Diagnostics;

/// <summary>Commands as root, without a question for the password.</summary>
internal static class Root
{
    /// <summary>Runs a command that has to succeed.</summary>
    public static async Task RunAsync(string command)
    {
        ProcessTextOutput output = await ReadAsync(command);
        if (output.ExitStatus.ExitCode != 0)
        {
            throw new InvalidOperationException($"{command}: {output.StandardError.Trim()}");
        }
    }

    /// <summary>Reads what a command writes, whether or not it succeeds.</summary>
    public static async Task<string> TryReadAsync(string command) =>
        (await ReadAsync(command)).StandardOutput;

    private static Task<ProcessTextOutput> ReadAsync(string command) =>
        Process.RunAndCaptureTextAsync(
            new ProcessStartInfo("sudo", $"-n {command}")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            }
        );
}
