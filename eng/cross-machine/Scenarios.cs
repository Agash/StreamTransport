/// <summary>The scenarios: every codec with every profile, then each transport switch on its own.</summary>
internal static class Scenarios
{
    private static readonly string[] s_codecs = ["h264", "h265", "av1"];
    private static readonly string[] s_profiles = ["interactive", "screen", "irl", "avatar"];

    public static IEnumerable<Scenario> All(Fleet fleet)
    {
        foreach (string codec in s_codecs)
        {
            foreach (string profile in s_profiles)
            {
                // An avatar is sent with alpha, which every receiver checks.
                bool alpha = string.Equals(profile, "avatar", StringComparison.Ordinal);
                string[] picture = alpha ? ["--pixel-format", "bgra"] : [];
                yield return new(
                    $"{codec}-{profile}",
                    ["--codec", codec, "--profile", profile, .. picture],
                    ["--codec", codec, .. picture]
                )
                {
                    Check = (_, received) =>
                        [
                            .. Expect(
                                received.Says($"Negotiated Video codec {codec.ToUpperInvariant()}"),
                                $"the codec is not {codec}"
                            ),
                            .. Expect(
                                !alpha
                                    || received.Measured is { } m
                                        && m.WithAlpha >= m.Frames * 99 / 100,
                                $"{received.Measured?.WithAlpha} of {received.Measured?.Frames} frames kept their alpha"
                            ),
                        ],
                };
            }
        }

        yield return Switched("cryptex-off", ["--cryptex", "off"]) with
        {
            Check = static (sent, _) =>
                Expect(sent.Says("Agreed: Cryptex False"), "Cryptex is used though it is off"),
            Wire = new() { Cryptex = false },
        };
        yield return Switched(
            "extension-encryption",
            ["--cryptex", "off", "--extension-encryption", "on"]
        ) with
        {
            Check = static (sent, _) =>
                Expect(
                    sent.Says("encrypted extensions True"),
                    "no extension is encrypted (RFC 6904)"
                ),
            Wire = new() { Cryptex = false },
        };
        yield return Switched("path-mtu-off", ["--path-mtu", "off"]) with
        {
            Check = static (sent, _) =>
                Expect(!sent.Says("Path MTU:"), "the path MTU is searched though that is off"),
        };
        yield return Switched("fec", ["--fec", "on"]) with
        {
            Check = static (sent, _) =>
                Expect(sent.Says("protects its video True"), "FlexFEC is not agreed"),
        };
        yield return Switched("playout-delay", ["--playout-delay", "80-200"]) with
        {
            Check = static (_, received) => Expect(received.Measured is { }, "nothing measured"),
            MostDelay = 0.250,
        };

        // RFC 8837 table 1 for audio and interactive video; very low is lower effort (RFC 8622).
        yield return Priority("verylow", [1, 8], [1, 8]);
        yield return Priority("low", [0], [0]);
        yield return Priority("high", [46], [34, 36]);

        // RFC 8445 section 9: a restart from either side keeps the media going.
        yield return new("restart-publisher", ["--restart-after", "15"], [])
        {
            Check = static (sent, _) => Restarted(sent),
        };
        yield return new("restart-subscriber", [], ["--restart-after", "12"])
        {
            Check = static (sent, _) => Restarted(sent),
        };
        if (fleet.AddressPrefix is not null)
        {
            yield return new("address-change", [], []) { Addresses = AddressChange.PublisherMoves };
            yield return new("address-change-viewer", [], [])
            {
                Addresses = AddressChange.ViewerMoves,
            };
            yield return new("address-lost", [], [])
            {
                Addresses = AddressChange.PublisherLosesOne,
                Check = static (sent, _) =>
                    Expect(sent.Says("its address went away"), "the address in use did not go"),
            };
        }

        if (fleet.SpareAddress is not null)
        {
            yield return new("link-cut", [], [])
            {
                Addresses = AddressChange.PublisherLosesLink,
                Check = static (sent, _) =>
                    Expect(sent.Says("ICE switched to pair"), "the media stayed on the cut link"),
            };
            yield return new("link-cut-viewer", [], [])
            {
                Addresses = AddressChange.ViewerLosesLink,
            };
        }

        if (fleet.Turn is { } turn)
        {
            string[] relayed =
            [
                "--turn",
                turn.Url,
                "--turn-user",
                turn.User,
                "--turn-password",
                turn.Password,
                "--ice-policy",
                "relay",
            ];
            yield return new("turn", relayed, relayed)
            {
                Check = static (sent, _) =>
                    Expect(
                        sent.Counter(
                            "streamtransport.webrtc.ice.selected_paths",
                            "local_kind=relay"
                        ) > 0,
                        "the path is not relayed"
                    ),
                Wire = new() { Relayed = true },
            };
        }
    }

    private static IEnumerable<string> Restarted(PeerLog sent) =>
        Expect(sent.Counter("streamtransport.webrtc.ice.restarts") > 0, "ICE was not restarted");

    private static Scenario Switched(string name, string[] switches) =>
        new(name, switches, switches);

    private static Scenario Priority(string priority, int[] audio, int[] video) =>
        Switched($"priority-{priority}", ["--priority", priority]) with
        {
            Wire = new() { AudioMarks = audio, VideoMarks = video },
        };

    private static IEnumerable<string> Expect(bool holds, string otherwise) =>
        holds ? [] : [otherwise];
}
