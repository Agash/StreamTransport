/// <summary>What the link does to traffic.</summary>
/// <param name="Rate">The rate towards the subscriber, the direction media takes, as tc writes it.</param>
/// <param name="Delay">The delay each way in milliseconds; a round trip takes twice as long.</param>
/// <param name="Jitter">How far the delay varies, in milliseconds.</param>
/// <param name="Loss">The loss towards the subscriber: a percentage, or a model of netem's with its parameters.</param>
internal sealed record LinkShape(string Rate, int Delay, int Jitter = 0, string Loss = "0%")
{
    /// <summary>Gets how many packets wait before the bottleneck drops them.</summary>
    public int Queue { get; init; } = 1000;

    /// <summary>Gets the loss towards the publisher, which only feedback suffers.</summary>
    public string ReturnLoss { get; init; } = "0%";

    /// <summary>Gets the largest packet in bytes.</summary>
    public int Mtu { get; init; } = 1500;

    /// <summary>
    /// Gets a value indicating whether the bottleneck is a DualPI2 queue (RFC 9332), which marks packets instead of
    /// letting them wait.
    /// </summary>
    public bool MarksCongestion { get; init; }
}

/// <summary>A run: the links, and what happens to the first a third of the way in.</summary>
/// <param name="Name">What the command line calls it.</param>
/// <param name="Links">The links, the preferred one first.</param>
internal sealed record Profile(string Name, params IReadOnlyList<LinkShape> Links)
{
    private static readonly LinkShape _plain = new("8mbit", 25);
    private static readonly string[] _field = ["--profile", "irl"];
    private static readonly LinkShape _silent = _plain with { Loss = "100%", ReturnLoss = "100%" };
    private static readonly LinkShape _secondModem = new("8mbit", 40, 8, "0.5%");

    /// <summary>Gets every run.</summary>
    public static IReadOnlyList<Profile> All { get; } =
    [
        new("clean", new LinkShape("50mbit", 10)),
        new("lte", new LinkShape("8mbit", 25, 8, "0.5%")),
        // The two halves of lte, to tell which one a result comes from.
        new("jitter", new LinkShape("8mbit", 25, 8)),
        new("loss", new LinkShape("8mbit", 25, 0, "0.5%")),
        new("lossy", new LinkShape("20mbit", 20, 2, "3%")),
        new("step", new LinkShape("20mbit", 20)) { Disturbed = new LinkShape("2500kbit", 20) },
        new("bloat", new LinkShape("4mbit", 20) { Queue = 2000 }),
        new("l4s", new LinkShape("10mbit", 15) { MarksCongestion = true }),
        // Losses that come in groups, after Gilbert and Elliott.
        new("burst", _plain with { Loss = "gemodel 0.5% 25% 70% 0%" }),
        new("feedback", _plain with { ReturnLoss = "10%" }),
        new("rttspike", _plain) { Disturbed = _plain with { Delay = 75 } },
        new("blackhole", _plain)
        {
            Disturbed = _plain with { Loss = "100%" },
            DisturbedFor = TimeSpan.FromSeconds(5),
        },
        new("mtu", _plain) { Disturbed = _plain with { Mtu = 1280 } },
        new("second-modem", _secondModem) { Publisher = _field },
        // A field unit whose only modem dials in again, with two modems, and with one router that has both.
        new("modem-reconnect", _plain)
        {
            Unplugged = true,
            DisturbedFor = TimeSpan.FromSeconds(6),
            Publisher = _field,
        },
        new("modem-unplugged", _plain, _secondModem) { Unplugged = true, Publisher = _field },
        new("modem-silent", _plain, _secondModem) { Disturbed = _silent, Publisher = _field },
        new("modem-slow", _plain, _secondModem)
        {
            Disturbed = _plain with { Rate = "400kbit", Delay = 250 },
            Publisher = _field,
        },
        new("router-failover", _plain, _secondModem)
        {
            Unplugged = true,
            BehindRouter = true,
            Publisher = _field,
        },
    ];

    /// <summary>Gets a value indicating whether the first link is unplugged in the middle of the run.</summary>
    public bool Unplugged { get; init; }

    /// <summary>Gets a value indicating whether the links are a router's, which the publisher is behind.</summary>
    public bool BehindRouter { get; init; }

    /// <summary>Gets the publisher's options.</summary>
    public IReadOnlyList<string> Publisher { get; init; } = [];

    /// <summary>Gets the first link in the middle of the run; null for one that stays as it is.</summary>
    public LinkShape? Disturbed { get; init; }

    /// <summary>Gets how long the middle lasts; a third of the run when null.</summary>
    public TimeSpan? DisturbedFor { get; init; }
}
