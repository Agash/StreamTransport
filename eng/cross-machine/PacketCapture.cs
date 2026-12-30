using System.Buffers.Binary;
using System.IO.Hashing;
using System.Net;

/// <summary>What a session's packets must be on the wire.</summary>
internal sealed record WireExpectation
{
    /// <summary>Whether RTP header extensions travel encrypted as Cryptex (RFC 9335).</summary>
    public bool Cryptex { get; init; } = true;

    /// <summary>Whether media goes through a TURN server.</summary>
    public bool Relayed { get; init; }

    /// <summary>The DSCP values audio may carry (RFC 8837 table 1).</summary>
    public int[] AudioMarks { get; init; } = [46];

    /// <summary>The DSCP values video may carry.</summary>
    public int[] VideoMarks { get; init; } = [36, 38];
}

/// <summary>One UDP datagram seen.</summary>
internal sealed record Datagram(
    double At,
    IPEndPoint From,
    IPEndPoint To,
    int Dscp,
    int Ecn,
    bool Fragment,
    byte[] Payload
);

/// <summary>The sessions' UDP datagrams in a pcap file, checked against the RFCs.</summary>
internal sealed class PacketCapture(IReadOnlyList<Datagram> datagrams)
{
    private const uint StunCookie = 0x2112A442;
    private const int AudioPayloadType = 111;
    private const int TurnPort = 3478;

    // Seconds after the first packet in which a path may still be tested.
    private const double PathTest = 3;

    /// <summary>Reads a capture of the "any" device (SLL, SLL2) or of an Ethernet one.</summary>
    public static PacketCapture Read(string file)
    {
        ReadOnlySpan<byte> data = File.ReadAllBytes(file);
        List<Datagram> seen = [];
        if (
            data.Length < 24
            || BinaryPrimitives.ReadUInt32LittleEndian(data) is not (0xA1B2C3D4 or 0xA1B23C4D)
        )
        {
            return new PacketCapture(seen);
        }

        double fraction = BinaryPrimitives.ReadUInt32LittleEndian(data) == 0xA1B2C3D4 ? 1e-6 : 1e-9;
        (int link, int protocolAt) = BinaryPrimitives.ReadUInt32LittleEndian(data[20..]) switch
        {
            276 => (20, 0),
            113 => (16, 14),
            1 => (14, 12),
            uint other => throw new NotSupportedException($"Link type {other} is not read."),
        };
        data = data[24..];
        while (data.Length >= 16)
        {
            double at =
                BinaryPrimitives.ReadUInt32LittleEndian(data)
                + (BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) * fraction);
            int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
            if (length > data.Length - 16)
            {
                break;
            }

            ReadOnlySpan<byte> frame = data.Slice(16, length);
            data = data[(16 + length)..];
            if (
                frame.Length > link
                && Parse(
                    at,
                    BinaryPrimitives.ReadUInt16BigEndian(frame[protocolAt..]),
                    frame[link..]
                )
                    is { } datagram
            )
            {
                seen.Add(datagram);
            }
        }

        return new PacketCapture(seen);
    }

    /// <summary>Checks the sessions' packets.</summary>
    /// <param name="expected">What the scenario puts on the wire.</param>
    /// <returns>What was wrong.</returns>
    public IReadOnlyList<string> Check(WireExpectation expected)
    {
        // A session's flows are those ICE checks run on; everything else on the machine is not ours.
        HashSet<(IPEndPoint, IPEndPoint)> flows =
        [
            .. datagrams.Where(static d => IsStun(d.Payload)).Select(static d => Flow(d)),
        ];
        Datagram[] ours = [.. datagrams.Where(d => flows.Contains(Flow(d)))];
        List<string> problems = [];
        if (ours.Length == 0)
        {
            return ["no session was captured"];
        }

        Report(
            problems,
            ours.Where(static d => d.Fragment),
            "IP fragments; media must fit the path MTU (RFC 8899)"
        );
        Report(
            problems,
            ours.Where(static d => Kind(d.Payload) == PacketKind.Unknown),
            "datagrams no protocol of RFC 7983 owns"
        );
        Report(
            problems,
            ours.Where(static d => IsStun(d.Payload) && !HasFingerprint(d.Payload)),
            "STUN messages without a right FINGERPRINT (RFC 8489 section 14.7)"
        );
        Report(
            problems,
            ours.Where(static d => IsCheck(d.Payload) && !IsWholeCheck(d.Payload)),
            "ICE checks without USERNAME, MESSAGE-INTEGRITY, PRIORITY and a role (RFC 8445 section 7.1)"
        );
        if (expected.Relayed)
        {
            if (!ours.Any(static d => Kind(d.Payload) == PacketKind.TurnChannel))
            {
                problems.Add("no TURN channel data (RFC 8656 section 12)");
            }

            // What a client sends its server is marked like media on a direct path; the server copies the field to
            // the peer's side (RFC 8656 section 15), which is up to the server.
            CheckMarks(
                problems,
                [
                    .. ours.Where(static d =>
                            Kind(d.Payload) == PacketKind.TurnChannel
                            && d.To.Port == TurnPort
                            && d.Payload.Length > 16
                        )
                        .Select(static d => d with { Payload = d.Payload[4..] })
                        .Where(static d => Kind(d.Payload) == PacketKind.Rtp),
                ],
                expected
            );
            return problems;
        }

        foreach (
            IGrouping<(IPEndPoint, IPEndPoint), Datagram> flow in ours.GroupBy(static d => Flow(d))
        )
        {
            CheckMedia(problems, [.. flow.OrderBy(static d => d.At)], expected);
        }

        CheckMarks(
            problems,
            [.. ours.Where(static d => Kind(d.Payload) == PacketKind.Rtp)],
            expected
        );
        return problems;
    }

    private static void CheckMarks(
        List<string> problems,
        Datagram[] media,
        WireExpectation expected
    )
    {
        if (media.Length == 0)
        {
            problems.Add("no RTP");
            return;
        }

        Marks(
            problems,
            "audio",
            media.Where(static d => PayloadType(d) == AudioPayloadType),
            expected.AudioMarks
        );
        Marks(
            problems,
            "video",
            media.Where(static d => PayloadType(d) != AudioPayloadType),
            expected.VideoMarks
        );

        // The first packets test the path with a few marks (RFC 6679 section 7.2.1); after that all media is marked,
        // apart from a short test after an outage.
        foreach (
            IGrouping<(IPEndPoint, IPEndPoint), Datagram> sent in media.GroupBy(static d =>
                (d.From, d.To)
            )
        )
        {
            double start = sent.Min(static d => d.At);
            Datagram[] later = [.. sent.Where(d => d.At > start + PathTest)];
            int marked = later.Count(static d => d.Ecn != 0);
            if (later.Length > 100 && marked < 0.8 * later.Length)
            {
                problems.Add(
                    $"{marked} of {later.Length} RTP packets from {sent.Key.Item1} are ECN-capable (RFC 6679, RFC 8888)"
                );
            }
        }
    }

    private static void CheckMedia(List<string> problems, Datagram[] flow, WireExpectation expected)
    {
        double firstRtp = flow.Where(static d => Kind(d.Payload) == PacketKind.Rtp)
            .Select(static d => d.At)
            .DefaultIfEmpty(-1)
            .First();
        if (firstRtp < 0)
        {
            return;
        }

        (IPEndPoint A, IPEndPoint B) name = Flow(flow[0]);
        Report(
            problems,
            flow.Where(d =>
                Kind(d.Payload) == PacketKind.Rtp && Extended(d) && IsCryptex(d) != expected.Cryptex
            ),
            expected.Cryptex
                ? "RTP packets with readable header extensions (RFC 9335)"
                : "RTP packets with Cryptex though it is off"
        );
        // The certificates of DTLS 1.3 are encrypted (RFC 9147 section 5.2): in the clear it is an older version.
        Report(
            problems,
            flow.Where(static d => d.Payload is [22, _, _, _, _, _, _, _, _, _, _, _, _, 11, ..]),
            "certificates in the clear"
        );

        // Consent is asked for every 5 seconds, give or take a fifth (RFC 7675 section 5.1).
        foreach (
            IGrouping<IPEndPoint, Datagram> side in flow.Where(d =>
                    IsCheck(d.Payload) && d.At >= firstRtp
                )
                .GroupBy(static d => d.From)
        )
        {
            double[] times = [.. side.Select(static d => d.At)];
            double gap = times.Zip(times.Skip(1), static (a, b) => b - a).DefaultIfEmpty(0).Max();
            if (gap > 6.5)
            {
                problems.Add(
                    $"{gap:0.0} s without a consent check from {side.Key} on {name.A} - {name.B}"
                );
            }
        }
    }

    private static void Marks(
        List<string> problems,
        string what,
        IEnumerable<Datagram> packets,
        int[] allowed
    )
    {
        foreach (
            IGrouping<(IPAddress Address, int Dscp), Datagram> marked in packets.GroupBy(static d =>
                (d.From.Address, d.Dscp)
            )
        )
        {
            // A few packets go out before a path is marked, or after a mark is found to be dropped.
            if (!allowed.Contains(marked.Key.Dscp) && marked.Count() > 20)
            {
                problems.Add(
                    $"{marked.Count()} {what} packets from {marked.Key.Address} marked {marked.Key.Dscp}, not {string.Join(" or ", allowed)} (RFC 8837)"
                );
            }
        }
    }

    private static void Report(List<string> problems, IEnumerable<Datagram> wrong, string what)
    {
        Datagram[] all = [.. wrong];
        if (all.Length > 0)
        {
            problems.Add(
                $"{all.Length} {what}; the first from {all[0].From} to {all[0].To}: {Convert.ToHexStringLower(all[0].Payload.AsSpan(0, Math.Min(24, all[0].Payload.Length)))}"
            );
        }
    }

    // RFC 7983 section 7, with RTCP told from RTP by its packet type (RFC 5761 section 4).
    private static PacketKind Kind(byte[] payload) =>
        payload switch
        {
            [<= 3, ..] => PacketKind.Stun,
            [>= 20 and <= 63, ..] => PacketKind.Dtls,
            [>= 64 and <= 79, ..] => PacketKind.TurnChannel,
            [>= 128 and <= 191, >= 192 and <= 223, ..] => PacketKind.Rtcp,
            [>= 128 and <= 191, _, ..] => PacketKind.Rtp,
            _ => PacketKind.Unknown,
        };

    private static bool IsStun(byte[] payload) =>
        payload.Length >= 20
        && payload[0] <= 3
        && BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(4)) == StunCookie;

    // A Binding request between peers; one without a USERNAME asks a STUN server.
    private static bool IsCheck(byte[] payload) =>
        IsStun(payload) && BinaryPrimitives.ReadUInt16BigEndian(payload) == 1;

    private static bool IsWholeCheck(byte[] payload)
    {
        HashSet<int> attributes = [.. Attributes(payload).Select(static a => a.Type)];
        return attributes.Contains(0x0006)
            && (attributes.Contains(0x0008) || attributes.Contains(0x001C))
            && attributes.Contains(0x0024)
            && (attributes.Contains(0x8029) || attributes.Contains(0x802A));
    }

    private static bool HasFingerprint(byte[] payload)
    {
        // Requests to a TURN server need none; the peers' checks do (RFC 8445 section 7.1).
        if ((BinaryPrimitives.ReadUInt16BigEndian(payload) & 0x3EEF) != 1)
        {
            return true;
        }

        (int type, int at) = Attributes(payload).LastOrDefault();
        return type == 0x8028
            && BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(at))
                == (Crc32.HashToUInt32(payload.AsSpan(0, at - 4)) ^ 0x5354554E);
    }

    private static List<(int Type, int At)> Attributes(byte[] payload)
    {
        List<(int, int)> found = [];
        int at = 20;
        while (at + 4 <= payload.Length)
        {
            found.Add((BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(at)), at + 4));
            at += 4 + ((BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(at + 2)) + 3) & ~3);
        }

        return found;
    }

    private static int PayloadType(Datagram rtp) => rtp.Payload[1] & 0x7F;

    private static bool Extended(Datagram rtp) => (rtp.Payload[0] & 0x10) != 0;

    private static bool IsCryptex(Datagram rtp) =>
        BinaryPrimitives.ReadUInt16BigEndian(rtp.Payload.AsSpan(12 + ((rtp.Payload[0] & 0xF) * 4)))
            is 0xC0DE
                or 0xC2DE;

    private static (IPEndPoint A, IPEndPoint B) Flow(Datagram datagram) =>
        string.CompareOrdinal(datagram.From.ToString(), datagram.To.ToString()) < 0
            ? (datagram.From, datagram.To)
            : (datagram.To, datagram.From);

    private static Datagram? Parse(double at, int protocol, ReadOnlySpan<byte> packet)
    {
        int traffic;
        bool fragment = false;
        IPAddress from;
        IPAddress to;
        ReadOnlySpan<byte> udp;
        if (protocol == 0x0800 && packet is [_, _, _, _, _, _, _, _, _, 17, ..])
        {
            traffic = packet[1];
            fragment = (BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) & 0x3FFF) != 0;
            from = new IPAddress(packet.Slice(12, 4));
            to = new IPAddress(packet.Slice(16, 4));
            udp = packet[((packet[0] & 0xF) * 4)..];
        }
        else if (protocol == 0x86DD && packet is [_, _, _, _, _, _, 17, ..])
        {
            traffic = (BinaryPrimitives.ReadUInt16BigEndian(packet) >> 4) & 0xFF;
            from = new IPAddress(packet.Slice(8, 16));
            to = new IPAddress(packet.Slice(24, 16));
            udp = packet[40..];
        }
        else
        {
            return null;
        }

        return udp.Length <= 8
            ? null
            : new Datagram(
                at,
                new IPEndPoint(from, BinaryPrimitives.ReadUInt16BigEndian(udp)),
                new IPEndPoint(to, BinaryPrimitives.ReadUInt16BigEndian(udp[2..])),
                traffic >> 2,
                traffic & 3,
                fragment,
                udp[8..].ToArray()
            );
    }

    private enum PacketKind
    {
        Unknown,
        Stun,
        Dtls,
        TurnChannel,
        Rtp,
        Rtcp,
    }
}
