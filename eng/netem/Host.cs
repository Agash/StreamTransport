using System.Diagnostics;

/// <summary>A machine of the rig: a network namespace with its own interfaces and routes.</summary>
/// <param name="Name">The namespace's name.</param>
internal sealed record Host(string Name)
{
    /// <summary>Makes it, with nothing but its loopback interface.</summary>
    public async Task CreateAsync()
    {
        await Root.RunAsync($"ip netns add {Name}");
        await IpAsync("link set lo up");
    }

    /// <summary>Starts a program on it as the user who runs the script, writing to a file.</summary>
    public Process Start(string log, IEnumerable<string> command)
    {
        // The variables the program needs are named: sudo passes on few of them.
        string[] environment =
        [
            $"PATH={Environment.GetEnvironmentVariable("PATH")}",
            $"DOTNET_ROOT={Environment.GetEnvironmentVariable("DOTNET_ROOT")}",
        ];
        string enter = $"-n ip netns exec {Name} sudo -n -H -u {Environment.UserName} env";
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

    /// <summary>Records the first 200 bytes of every UDP packet on it.</summary>
    public Process Capture(string file)
    {
        string record = $"-n ip netns exec {Name} tcpdump -q -i any -s 200 udp -w";
        return Process.Start("sudo", [.. record.Split(' '), file]);
    }

    /// <summary>Reads what its queues counted.</summary>
    public Task<string> CountersAsync() =>
        Root.TryReadAsync($"ip netns exec {Name} tc -s qdisc show");

    /// <summary>Runs ip on it.</summary>
    public Task IpAsync(string arguments) => Root.RunAsync($"ip -n {Name} {arguments}");

    /// <summary>Runs another command on it.</summary>
    public Task RunAsync(string command) => Root.RunAsync($"ip netns exec {Name} {command}");

    /// <summary>Ends what runs on it, and takes it down with its interfaces.</summary>
    public async Task RemoveAsync()
    {
        string running = await Root.TryReadAsync($"ip netns pids {Name}");
        if (running.Length > 0)
        {
            _ = await Root.TryReadAsync($"kill {running.ReplaceLineEndings(" ")}");
        }

        _ = await Root.TryReadAsync($"ip netns del {Name}");
    }
}
