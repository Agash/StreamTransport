/// <summary>
/// A publisher and a subscriber on hosts of their own. One or more links lead from the publisher to the internet, a
/// host that forwards, where the subscriber has one address. The publisher has the links itself, or is behind a router
/// that has them.
/// </summary>
internal sealed class Rig : IAsyncDisposable
{
    private readonly Host _router = new("st-rig-r");
    private readonly Host _internet = new("st-rig-i");

    private Rig() { }

    /// <summary>The subscriber's address, which every link leads to.</summary>
    public const string SubscriberAddress = "fd5e:57:ff::2";

    /// <summary>Gets the host the publisher is on.</summary>
    public Host Publisher { get; } = new("st-rig-a");

    /// <summary>Gets the host the subscriber and the relay are on.</summary>
    public Host Subscriber { get; } = new("st-rig-b");

    /// <summary>Gets the links; traffic without a choice of its own takes the first.</summary>
    public IReadOnlyList<ShapedLink> Links { get; private set; } = [];

    /// <summary>Makes the rig of a run, in place of one an interrupted run left behind.</summary>
    public static async Task<Rig> CreateAsync(Profile profile)
    {
        Rig rig = new();
        await rig.DisposeAsync();
        await rig.Publisher.CreateAsync();
        await rig.Subscriber.CreateAsync();
        await rig._internet.CreateAsync();
        await JoinAsync(rig.Subscriber, rig._internet, "rig-home", "fd5e:57:ff:");
        Host near = rig.Publisher;
        if (profile.BehindRouter)
        {
            near = rig._router;
            await rig.ConnectRouterAsync();
        }

        rig.Links = [.. profile.Links.Select((_, n) => new ShapedLink(n, near, rig._internet))];
        foreach ((ShapedLink link, LinkShape shape) in rig.Links.Zip(profile.Links))
        {
            await link.ConnectAsync();
            await link.ShapeAsync(shape);
        }

        return rig;
    }

    /// <summary>Ends what runs on the hosts, and takes them down.</summary>
    public async ValueTask DisposeAsync()
    {
        foreach (Host host in (Host[])[Publisher, _router, _internet, Subscriber])
        {
            await host.RemoveAsync();
        }
    }

    // Joins a host to one that forwards for it, over a cable that shapes nothing.
    private static async Task JoinAsync(Host host, Host gateway, string cable, string network)
    {
        await Root.RunAsync(
            $"ip link add {cable} netns {host.Name} type veth peer name {cable} netns {gateway.Name}"
        );
        await host.IpAsync($"link set {cable} up");
        await gateway.IpAsync($"link set {cable} up");
        await host.IpAsync($"addr add {network}:2/64 dev {cable} nodad");
        await gateway.IpAsync($"addr add {network}:1/64 dev {cable} nodad");
        await host.IpAsync($"route add default via {network}:1");
        await gateway.RunAsync("sysctl -q -w net.ipv6.conf.all.forwarding=1");
    }

    // The router gives every link its own address towards the subscriber (NAT), and forgets a link's flows with it.
    private async Task ConnectRouterAsync()
    {
        await _router.CreateAsync();
        await JoinAsync(Publisher, _router, "rig-lan", "fd5e:57:fe:");
        await _router.RunAsync("nft add table ip6 nat");
        await _router.RunAsync(
            "nft add chain ip6 nat out { type nat hook postrouting priority srcnat ; }"
        );
        await _router.RunAsync("nft add rule ip6 nat out oifname rig-a* masquerade");
    }
}
