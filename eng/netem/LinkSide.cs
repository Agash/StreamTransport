using System.Diagnostics;

/// <summary>One end of the link.</summary>
internal sealed record LinkSide(string Namespace, string Interface, string Address)
{
    /// <summary>Starts a program on this side as the user who runs the script, writing to a file.</summary>
    public Process Start(string log, IEnumerable<string> command)
    {
        // The variables the program needs are named: sudo passes on few of them.
        string[] environment =
        [
            $"PATH={Environment.GetEnvironmentVariable("PATH")}",
            $"DOTNET_ROOT={Environment.GetEnvironmentVariable("DOTNET_ROOT")}",
        ];
        string enter = $"-n ip netns exec {Namespace} sudo -n -H -u {Environment.UserName} env";
        Process process = Process.Start(
            new ProcessStartInfo("sudo", [.. enter.Split(' '), .. environment, .. command])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            }
        )!;
        TextWriter lines = TextWriter.Synchronized(new StreamWriter(log) { AutoFlush = true });
        process.OutputDataReceived += (_, line) => lines.WriteLine(line.Data);
        process.ErrorDataReceived += (_, line) => lines.WriteLine(line.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    /// <summary>Records the first 200 bytes of every UDP packet on this side.</summary>
    public Process Capture(string file)
    {
        string record = $"-n ip netns exec {Namespace} tcpdump -q -i {Interface} -s 200 udp -w";
        return Process.Start("sudo", [.. record.Split(' '), file]);
    }

    /// <summary>Reads what the queues of this side counted.</summary>
    public Task<string> CountersAsync() =>
        Root.TryReadAsync($"ip netns exec {Namespace} tc -s qdisc show dev {Interface}");

    /// <summary>Runs ip on this side.</summary>
    public Task IpAsync(string arguments) => Root.RunAsync($"ip -n {Namespace} {arguments}");

    /// <summary>Runs tc on this side.</summary>
    public Task TcAsync(string arguments) =>
        Root.RunAsync($"ip netns exec {Namespace} tc {arguments}");
}
