/// <summary>One way to run a session, and what must come of it.</summary>
/// <param name="Name">The scenario's name, also its results' folder.</param>
/// <param name="Publisher">The publisher's switches.</param>
/// <param name="Subscriber">The subscribers' switches.</param>
internal sealed record Scenario(string Name, string[] Publisher, string[] Subscriber)
{
    // Lip sync a viewer does not notice (ITU-R BT.1359: 45 ms early to 125 ms late).
    private const double MostOffset = 45;

    // A station that scans once in a run stops for less than one hundredth of it.
    private const double MostStalled = 0.02;

    /// <summary>Checks beyond the ones every run has: the publisher's log and one subscriber's.</summary>
    public Func<PeerLog, PeerLog, IEnumerable<string>> Check { get; init; } = static (_, _) => [];

    /// <summary>What the packets on the wire must be.</summary>
    public WireExpectation Wire { get; init; } = new();

    /// <summary>
    /// The longest mean time from capture to output, in seconds, on a local network: under the 150 ms of
    /// ITU-T G.114 that a conversation does not notice. The session measures it itself, by the sender's clock.
    /// </summary>
    public double MostDelay { get; init; } = 0.150;

    /// <summary>What happens to a machine's addresses in the middle of the run.</summary>
    public AddressChange Addresses { get; init; }

    /// <summary>The frame rate sent.</summary>
    public int FrameRate { get; init; } = 60;

    /// <summary>Runs it with a publisher, every other machine subscribing.</summary>
    /// <returns>What was wrong, and what an unsteady network explains.</returns>
    public async Task<Outcome> RunAsync(Fleet fleet, string publisher, int seconds, string folder)
    {
        Directory.CreateDirectory(folder);
        var cut = LinkCut.For(Addresses, fleet, publisher);
        fleet = cut is null ? fleet : fleet.OverSpare();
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

        Dictionary<string, LinkProbe> links = [];
        foreach ((string name, Machine machine) in fleet.Machines)
        {
            if (cut is null && machine.Host is { } host)
            {
                links[name] = new LinkProbe();
                running.Add(links[name].RunAsync(host, TimeSpan.FromSeconds(publishing)));
            }
        }

        var move = AddressMove.For(Addresses, fleet, publisher);
        if (move is not null)
        {
            await move.PrepareAsync();
        }

        bool publisherMoves = string.Equals(move?.Name, publisher, StringComparison.Ordinal);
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
                        .. publisherMoves ? move!.Switches : [],
                    ]),
                limit,
                Path.Combine(folder, $"{publisher}-publisher.log")
            )
        );
        await published.Ready;

        Dictionary<string, PeerLog> received = [];
        foreach ((string name, Machine machine) in fleet.Machines)
        {
            if (string.Equals(name, publisher, StringComparison.Ordinal) && !machine.ReceivesItself)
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
                        .. Moves(name) ? move!.Switches : [],
                    ]),
                    limit,
                    Path.Combine(folder, $"{name}-subscriber.log")
                )
            );
        }

        if (move is not null)
        {
            running.Add(move.RunAsync(publisherMoves ? published : received[move.Name], seconds));
        }

        if (cut is not null)
        {
            running.Add(cut.RunAsync(seconds));
        }

        await Task.WhenAll(running);

        // The breaker answers a link that stands still as RFC 8083 section 4.3 asks.
        bool stalled = links.Values.Any(static l => l.Share >= MostStalled);
        ILookup<bool, string> complaints = published.Complaints.ToLookup(c =>
            (stalled && c.Contains("Circuit breaker", StringComparison.Ordinal))
            || ((publisherMoves || cut?.Name == publisher) && IsGap(c))
        );
        List<string> problems = [.. complaints[false].Select(c => $"{publisher}: {c}")];
        List<string> notes = [.. complaints[true].Select(c => $"{publisher}: {c}")];
        foreach ((string name, PeerLog log) in received)
        {
            bool local = string.Equals(name, publisher, StringComparison.Ordinal) && !Wire.Relayed;
            LinkProbe[] crossed = local
                ? []
                :
                [
                    .. links
                        .Where(l =>
                            string.Equals(l.Key, publisher, StringComparison.Ordinal)
                            || string.Equals(l.Key, name, StringComparison.Ordinal)
                            || (Wire.Relayed && IsTurnServer(fleet.Machines[l.Key]))
                        )
                        .Select(static l => l.Value),
                ];
            bool steady = crossed.Sum(static l => l.Share) < MostStalled;
            if (!steady)
            {
                notes.Add(
                    $"{name}: the link stood still for {crossed.Sum(static l => l.Share):P1} of the run"
                );
            }

            foreach (string complaint in log.Complaints.Where(static c => !IsLate(c)))
            {
                ((Moves(name) || cut?.Name == name) && IsGap(complaint) ? notes : problems).Add(
                    $"{name}: {complaint}"
                );
            }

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
            // One short stop moves the click that falls into it, and nothing else; a change of path is one.
            bool stopped = Addresses != AddressChange.None || crossed.Any(static l => l.Stopped);
            (stopped ? notes : problems).AddRange(SingleClicks(log).Select(p => $"{name}: {p}"));
        }

        foreach ((string name, string file) in captures)
        {
            problems.AddRange(
                PacketCapture.Read(file).Check(Wire).Select(p => $"wire at {name}: {p}")
            );
        }

        return new Outcome(
            problems,
            notes,
            [
                .. Cost($"{publisher} sending", published),
                .. received.SelectMany(static r => Cost($"{r.Key} receiving", r.Value)),
            ]
        );

        bool IsTurnServer(Machine machine) =>
            fleet.Turn is { } turn
            && machine.Host is { } host
            && turn.Url.Contains(host, StringComparison.Ordinal);

        // A publisher that also receives its own stream keeps its addresses on that side.
        bool Moves(string viewer) =>
            !publisherMoves && string.Equals(move?.Name, viewer, StringComparison.Ordinal);

        // A host whose only address goes has no path until the next one is up.
        bool IsGap(string complaint) =>
            (
                move is { LeavesAGap: true }
                && complaint.Contains("no other path is up", StringComparison.Ordinal)
            )
            // The room's connection went with the cable. The peer learns the new addresses from the checks they send.
            || (
                cut is not null
                && complaint.Contains(
                    "Sending a local ICE candidate failed",
                    StringComparison.Ordinal
                )
            );

        static bool IsLate(string complaint) =>
            complaint.Contains("frames behind", StringComparison.Ordinal);
    }

    private static IEnumerable<string> Cost(string who, PeerLog log)
    {
        if (log.Cost is { } cost)
        {
            yield return $"{who}: {cost}";
        }

        if (log.Slowest is { } slowest)
        {
            yield return $"{who}: slowest frame {slowest}";
        }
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

        if (measured.Clicks < seconds - 8 || Math.Abs(measured.MeanOffset) > MostOffset)
        {
            yield return $"mean A/V offset {measured.MeanOffset} ms over {measured.Clicks} clicks";
        }
    }

    private static IEnumerable<string> SingleClicks(PeerLog log)
    {
        if (
            log.Measured is { } measured
            && (
                Math.Abs(measured.LeastOffset) > MostOffset
                || Math.Abs(measured.MostOffset) > MostOffset
            )
        )
        {
            yield return $"A/V offset {measured.LeastOffset} to {measured.MostOffset} ms at single clicks";
        }
    }
}

/// <summary>What came of a run.</summary>
/// <param name="Problems">What was wrong; empty when all is well.</param>
/// <param name="Notes">What was late on a network known to stall.</param>
/// <param name="Costs">What each process used, and its slowest frame.</param>
internal sealed record Outcome(
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Notes,
    IReadOnlyList<string> Costs
);
