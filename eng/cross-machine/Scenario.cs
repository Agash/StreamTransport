/// <summary>One way to run a session, and what must come of it.</summary>
/// <param name="Name">The scenario's name, also its results' folder.</param>
/// <param name="Publisher">The publisher's switches.</param>
/// <param name="Subscriber">The subscribers' switches.</param>
internal sealed record Scenario(string Name, string[] Publisher, string[] Subscriber)
{
    // Lip sync a viewer does not notice (ITU-R BT.1359: 45 ms early to 125 ms late).
    private const double MostOffset = 45;

    /// <summary>Checks beyond the ones every run has: the publisher's log and one subscriber's.</summary>
    public Func<PeerLog, PeerLog, IEnumerable<string>> Check { get; init; } = static (_, _) => [];

    /// <summary>What the packets on the wire must be.</summary>
    public WireExpectation Wire { get; init; } = new();

    /// <summary>
    /// The longest mean time from capture to output, in seconds, on a local network: under the 150 ms of
    /// ITU-T G.114 that a conversation does not notice. The session measures it itself, by the sender's clock.
    /// </summary>
    public double MostDelay { get; init; } = 0.150;

    /// <summary>The frame rate sent.</summary>
    public int FrameRate { get; init; } = 60;

    /// <summary>Runs it with a publisher, every other machine subscribing.</summary>
    /// <returns>What was wrong, and what an unsteady network explains.</returns>
    public async Task<Outcome> RunAsync(Fleet fleet, string publisher, int seconds, string folder)
    {
        Directory.CreateDirectory(folder);
        string room = $"cm{Guid.NewGuid():N}"[..12];
        string[] shared =
        [
            "--relay",
            fleet.Relay,
            "--insecure",
            "--room",
            room,
            "--counters",
            "--verbose",
        ];
        TimeSpan limit = TimeSpan.FromSeconds(seconds + 40);
        int publishing = seconds + 8;

        List<Task> running = [];
        Dictionary<string, string> captures = [];
        foreach ((string name, Machine machine) in fleet.Machines)
        {
            if (machine.StartCapture(publishing + 4) is { } capture)
            {
                string file = Path.Combine(folder, $"{name}.pcap");
                captures[name] = file;
                running.Add(SaveAsync(capture, file));
            }
        }

        PeerLog published = new();
        running.Add(
            published.FollowAsync(
                fleet
                    .Machines[publisher]
                    .Start([
                        "publish",
                        .. shared,
                        "--video",
                        "test:grain",
                        "--audio",
                        "test",
                        "--duration",
                        $"{publishing}",
                        .. Publisher,
                    ]),
                limit,
                Path.Combine(folder, $"{publisher}-publisher.log")
            )
        );
        await published.Ready;

        Dictionary<string, PeerLog> received = [];
        foreach ((string name, Machine machine) in fleet.Machines)
        {
            // A machine with an unsteady network also receives its own stream, which shows its receiver without it.
            if (
                string.Equals(name, publisher, StringComparison.Ordinal) && !machine.UnsteadyNetwork
            )
            {
                continue;
            }

            PeerLog log = new();
            received[name] = log;
            running.Add(
                log.FollowAsync(
                    machine.Start([
                        "subscribe",
                        .. shared,
                        "--video",
                        "none",
                        "--audio",
                        "none",
                        "--measure",
                        "--duration",
                        $"{seconds}",
                        .. Subscriber,
                    ]),
                    limit,
                    Path.Combine(folder, $"{name}-subscriber.log")
                )
            );
        }

        await Task.WhenAll(running);

        List<string> problems = [.. published.Complaints.Select(c => $"{publisher}: {c}")];
        List<string> notes = [];
        foreach ((string name, PeerLog log) in received)
        {
            bool local = string.Equals(name, publisher, StringComparison.Ordinal) && !Wire.Relayed;
            bool steady =
                local
                || !(
                    fleet.Machines[publisher].UnsteadyNetwork
                    || fleet.Machines[name].UnsteadyNetwork
                );
            problems.AddRange(log.Complaints.Where(c => !IsLate(c)).Select(c => $"{name}: {c}"));
            problems.AddRange(
                Connected(log).Concat(Check(published, log)).Select(p => $"{name}: {p}")
            );
            // An encoder that is too slow loses frames, and the ones it sends are still on time.
            (steady ? problems : notes).AddRange(Delay(log).Select(p => $"{name}: {p}"));

            // Every viewer has its own encoder, and several large pictures can be more than a GPU encodes in time.
            double skipped = published.Counter(
                "streamtransport.video.frames.dropped",
                "reason=encoder_busy"
            );
            bool overloaded = skipped > received.Count * seconds;
            if (overloaded)
            {
                notes.Add(
                    $"{publisher}: its encoder skipped {skipped} frames for {received.Count} viewers"
                );
            }

            (steady && !overloaded ? problems : notes).AddRange(
                log.Complaints.Where(IsLate)
                    .Concat(InTime(log, seconds))
                    .Select(p => $"{name}: {p}")
            );
        }

        foreach ((string name, string file) in captures)
        {
            problems.AddRange(
                PacketCapture.Read(file).Check(Wire).Select(p => $"wire at {name}: {p}")
            );
        }

        return new Outcome(problems, notes);

        static bool IsLate(string complaint) =>
            complaint.Contains("frames behind", StringComparison.Ordinal);
    }

    private static async Task SaveAsync(System.Diagnostics.Process capture, string file)
    {
        await using FileStream to = File.Create(file);
        await capture.StandardOutput.BaseStream.CopyToAsync(to);
    }

    private static IEnumerable<string> Connected(PeerLog log)
    {
        if (!log.Says("PeerConnection established (Dtls13"))
        {
            yield return "no DTLS 1.3 association";
        }

        if (log.Measured is not { Frames: > 0, Clicks: > 0 })
        {
            yield return "nothing measured";
        }
    }

    private IEnumerable<string> Delay(PeerLog log)
    {
        double mean = log.Mean("streamtransport.video.timing.end_to_end");
        if (mean > MostDelay)
        {
            yield return $"frames take {mean * 1000:0} ms from capture to output";
        }
    }

    // What a stalling network alone can break.
    private IEnumerable<string> InTime(PeerLog log, int seconds)
    {
        if (log.Measured is not { } measured)
        {
            yield break;
        }

        // Joining, probing the codecs and the first keyframe take a few seconds of the run.
        int least = (seconds - 6) * FrameRate * 95 / 100;
        if (measured.Frames < least)
        {
            yield return $"{measured.Frames} frames, fewer than {least}";
        }

        if (
            measured.Clicks < seconds - 8
            || Math.Abs(measured.LeastOffset) > MostOffset
            || Math.Abs(measured.MostOffset) > MostOffset
        )
        {
            yield return $"A/V offset {measured.MeanOffset} ms ({measured.LeastOffset} to {measured.MostOffset}) over {measured.Clicks} clicks";
        }
    }
}

/// <summary>What came of a run.</summary>
/// <param name="Problems">What was wrong; empty when all is well.</param>
/// <param name="Notes">What was late on a network known to stall.</param>
internal sealed record Outcome(IReadOnlyList<string> Problems, IReadOnlyList<string> Notes);
