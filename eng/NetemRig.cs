#!/usr/bin/env dotnet
#:include netem/Profile.cs
#:include netem/ShapedLink.cs
#:include netem/Host.cs
#:include netem/Rig.cs
#:include netem/Root.cs
#:property PublishAot=false
#:property GenerateDocumentationFile=false

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

// Runs a publisher and a measuring subscriber across shaped links: two network namespaces with the signaling relay on
// the far side, and a third one for a router. Each profile publishes the test signal, and reports how the sender's rate followed the link and what the
// receiver measured.
//
//   dotnet run eng/NetemRig.cs -- [--seconds <n>] [--capture] [--publisher "<options>"] [profile …]
//
// All profiles of netem/Profile.cs run when none is named. --capture records the subscriber's traffic with tcpdump;
// STUN in it is readable. --publisher adds options for the publisher, such as "--verbose --counters".
//
// Linux only. The namespaces, tc and nft need sudo without a password; the programs run as the calling user. Everything is
// IPv6. The logs are in artifacts/netem/<profile>/.

int seconds = 60;
bool capture = false;
string[] publisher = [];
List<Profile> profiles = [];
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--seconds" when i + 1 < args.Length:
            seconds = int.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--publisher" when i + 1 < args.Length:
            publisher = args[++i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            break;
        case "--capture":
            capture = true;
            break;
        case var name when Profile.All.FirstOrDefault(p => p.Name == name) is { } profile:
            profiles.Add(profile);
            break;
        default:
            Console.Error.WriteLine(
                $"'{args[i]}' is no option, and none of the profiles {string.Join(", ", Profile.All.Select(static p => p.Name))}."
            );
            return 2;
    }
}

string root = Path.GetFullPath(
    Path.Combine((string)AppContext.GetData("EntryPointFileDirectoryPath")!, "..")
);
string output = Path.Combine(root, "artifacts", "netem");
const string dotnet = "dotnet";
foreach (string sample in (string[])["Cli", "Relay"])
{
    using Process publish = Process.Start(
        dotnet,
        [
            .. "publish -c Release -v q -o".Split(' '),
            Path.Combine(output, "bin", sample),
            Path.Combine(root, "samples", $"StreamTransport.{sample}"),
        ]
    );
    await publish.WaitForExitAsync();
    if (publish.ExitCode != 0)
    {
        return publish.ExitCode;
    }
}

// The link outlives the process that made it, so stopping the rig still takes it down.
using CancellationTokenSource stopping = new();
using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
try
{
    foreach (Profile profile in profiles.Count > 0 ? profiles : Profile.All)
    {
        await RunAsync(profile, stopping.Token);
    }
}
catch (OperationCanceledException)
{
    return 130;
}

return 0;

void Stop(PosixSignalContext signal)
{
    signal.Cancel = true;
    stopping.Cancel();
}

async Task RunAsync(Profile profile, CancellationToken cancellationToken)
{
    string folder = Path.Combine(output, profile.Name);
    if (Directory.Exists(folder))
    {
        Directory.Delete(folder, recursive: true);
    }

    _ = Directory.CreateDirectory(folder);
    string publisherLog = Path.Combine(folder, "publisher.log");
    string subscriberLog = Path.Combine(folder, "subscriber.log");
    List<Process> processes = [];
    await using (Rig rig = await Rig.CreateAsync(profile))
    {
        if (capture)
        {
            processes.Add(rig.Subscriber.Capture(Path.Combine(folder, "capture.pcap")));
        }

        string host = $"[{Rig.SubscriberAddress}]:8080";
        string tool = Path.Combine(output, "bin", "Cli", "streamtransport.dll");
        string[] room = $"--relay ws://{host}/ws --insecure --room rig".Split(' ');
        processes.Add(
            rig.Subscriber.Start(
                Path.Combine(folder, "relay.log"),
                [
                    $"STREAMTRANSPORT_RELAY_URLS=http://{host}",
                    dotnet,
                    Path.Combine(output, "bin", "Relay", "StreamTransport.Relay.dll"),
                ]
            )
        );
        await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);

        // The publisher's hello creates the room, so it goes first.
        string[] signal = "--video test:grain --audio test".Split(' ');
        processes.Add(
            rig.Publisher.Start(
                publisherLog,
                [dotnet, tool, "publish", .. room, .. signal, .. profile.Publisher, .. publisher]
            )
        );
        await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
        string[] measure = "--video none --audio none --measure".Split(' ');
        processes.Add(
            rig.Subscriber.Start(subscriberLog, [dotnet, tool, "subscribe", .. room, .. measure])
        );

        var whole = TimeSpan.FromSeconds(seconds);
        TimeSpan third = whole / 3;
        await Task.Delay(third, cancellationToken);
        TimeSpan disturbed = TimeSpan.Zero;
        ShapedLink first = rig.Links[0];
        if (profile.Unplugged)
        {
            disturbed = profile.DisturbedFor ?? third;
            await first.DisconnectAsync();
            await Task.Delay(disturbed, cancellationToken);
            await first.ConnectAsync();
            await first.ShapeAsync(profile.Links[0]);
        }
        else if (profile.Disturbed is { } shape)
        {
            disturbed = profile.DisturbedFor ?? third;
            await first.ShapeAsync(shape);
            await Task.Delay(disturbed, cancellationToken);
            await first.ShapeAsync(profile.Links[0]);
        }

        await Task.Delay(whole - third - disturbed, cancellationToken);
        await File.WriteAllTextAsync(
            Path.Combine(folder, "qdisc.txt"),
            await rig.Publisher.CountersAsync(),
            cancellationToken
        );
    }

    foreach (Process process in processes)
    {
        await process.WaitForExitAsync(cancellationToken);
        process.Dispose();
    }

    string sent = await File.ReadAllTextAsync(publisherLog, cancellationToken);
    string received = await File.ReadAllTextAsync(subscriberLog, cancellationToken);
    Console.WriteLine($"== {profile.Name}");
    Console.WriteLine(
        $"  target kbit/s every 5 s: {string.Join(' ', Regex.Matches(sent, "[0-9]+(?= kbit/s target)"))}"
    );
    Console.WriteLine($"  received: {Last(received, "(?<=Test signal: ).*")}");
    Console.WriteLine($"  {Last(received, "decoded [0-9]+ video")}");
}

static string Last(string log, string pattern) =>
    Regex.Matches(log, pattern).LastOrDefault()?.Value ?? "nothing";
