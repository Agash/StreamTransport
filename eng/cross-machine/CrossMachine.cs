#!/usr/bin/env dotnet
#:include Machine.cs
#:include Scenario.cs
#:include Scenarios.cs
#:include PeerLog.cs
#:include AddressMove.cs
#:include LinkCut.cs
#:include AddressChange.cs
#:include PacketCapture.cs
#:include LinkProbe.cs
#:package System.IO.Hashing
#:property PublishAot=false
#:property GenerateDocumentationFile=false

using System.Diagnostics;

// Runs StreamTransport between real machines and checks the outcome: one machine publishes the test signal,
// the others receive and measure it, once for every scenario (codecs, profiles, and each transport switch).
// A machine that can capture packets also checks what is on the wire against the RFCs.
//
//   dotnet run eng/cross-machine/CrossMachine.cs -- <machines.json> [--only <text>] [--from <machine>] [--seconds <n>]
//
// machines.json names a running relay and the machines, each with the command line tool built there:
//
//   {
//     "relay": "ws://relay.example:8080/ws",
//     "turn": { "url": "turn:turn.example:3478", "user": "user", "password": "password" },
//     "machines": {
//       "desk": { "tool": "C:/src/StreamTransport/samples/.../streamtransport.exe" },
//       "box":  { "tool": "/home/me/.../streamtransport", "ssh": "me@box", "capture": "sudo -n timeout {seconds} tcpdump -i any -U -w - udp" },
//       "mac":  { "tool": "/Users/me/.../streamtransport", "ssh": "me@mac", "prefix": "caffeinate -i" }
//     }
//   }
//
// "receivesItself": true has a machine receive its own stream as well.
//
// For the runs that change addresses, "addressPrefix" names the network's IPv6 /64
// ("2001:db8:0:1:") and a machine has the two commands, such as
//   "addAddress": "sudo -n ip -6 addr add {address}/64 dev wlan0 valid_lft 180 preferred_lft 0",
//   "removeAddress": "sudo -n ip -6 addr del {address}/64 dev wlan0"
// They run in the remote machine's shell, and in PowerShell on this one.
//
// For the runs that cut a cable, this machine has a second connection: "spareAddress" is its address there, which ssh
// uses meanwhile, and its "cutLink" is a command that cuts the other one for some seconds.
//
// Each machine reached over ssh is pinged during a run. What comes late while its link stands still is noted
// and is no failure.
//
// Every run's logs and captures are in artifacts/cross-machine/<scenario>-<publisher>/.

string? only = Option("--only");
string? from = Option("--from");
int seconds = int.Parse(
    Option("--seconds") ?? "20",
    System.Globalization.CultureInfo.InvariantCulture
);
if (args.Length == 0 || !File.Exists(args[0]))
{
    Console.Error.WriteLine("Name the file that describes the machines.");
    return 2;
}

string[] known = ["--only", "--from", "--seconds"];
for (int i = 1; i < args.Length; i += 2)
{
    if (!known.Contains(args[i], StringComparer.Ordinal) || i + 1 == args.Length)
    {
        Console.Error.WriteLine(
            $"'{args[i]}' is not an option with a value: {string.Join(", ", known)}."
        );
        return 2;
    }
}

Fleet fleet = Fleet.Read(args[0]);
string results = Path.Combine("artifacts", "cross-machine");
int failed = 0;
int ran = 0;
var watch = Stopwatch.StartNew();
foreach (Scenario scenario in Scenarios.All(fleet))
{
    if (only is not null && !scenario.Name.Contains(only, StringComparison.OrdinalIgnoreCase))
    {
        continue;
    }

    foreach (string publisher in fleet.Machines.Keys)
    {
        if (from is not null && !string.Equals(from, publisher, StringComparison.Ordinal))
        {
            continue;
        }

        // Only a machine that can be given addresses, or has a connection to spare, can lose one.
        if (
            scenario.Addresses != AddressChange.None
            && AddressMove.For(scenario.Addresses, fleet, publisher) is null
            && LinkCut.For(scenario.Addresses, fleet, publisher) is null
        )
        {
            continue;
        }

        ran++;
        (IReadOnlyList<string> problems, IReadOnlyList<string> notes, IReadOnlyList<string> costs) =
            await scenario.RunAsync(
                fleet,
                publisher,
                seconds,
                Path.Combine(results, $"{scenario.Name}-{publisher}")
            );
        failed += problems.Count > 0 ? 1 : 0;
        Console.WriteLine(
            $"{(problems.Count == 0 ? "pass" : "FAIL")}  {scenario.Name} from {publisher}"
        );
        foreach (string problem in problems)
        {
            Console.WriteLine($"      {problem}");
        }

        foreach (string note in notes)
        {
            Console.WriteLine($"      unsteady network: {note}");
        }

        foreach (string cost in costs)
        {
            Console.WriteLine($"      {cost}");
        }
    }
}

Console.WriteLine($"{ran} runs, {failed} failed, {watch.Elapsed:mm\\:ss}");
return failed == 0 && ran > 0 ? 0 : 1;

string? Option(string name)
{
    int at = Array.IndexOf(args, name);
    return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
}
