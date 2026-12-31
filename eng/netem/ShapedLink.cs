/// <summary>Two network namespaces joined by a pair of virtual interfaces, whose traffic tc shapes.</summary>
internal sealed class ShapedLink : IAsyncDisposable
{
    private ShapedLink() { }

    /// <summary>Gets the side the publisher is on.</summary>
    public LinkSide Publisher { get; } = new("st-rig-a", "rig-a", "fd5e:57::1");

    /// <summary>Gets the side the subscriber and the relay are on.</summary>
    public LinkSide Subscriber { get; } = new("st-rig-b", "rig-b", "fd5e:57::2");

    /// <summary>Makes the link, in place of one an interrupted run left behind.</summary>
    public static async Task<ShapedLink> CreateAsync()
    {
        ShapedLink link = new();
        await link.DisposeAsync();
        (LinkSide near, LinkSide far) = (link.Publisher, link.Subscriber);
        await Root.RunAsync($"ip netns add {near.Namespace}");
        await Root.RunAsync($"ip netns add {far.Namespace}");
        await Root.RunAsync(
            $"ip link add {near.Interface} netns {near.Namespace} type veth peer name {far.Interface} netns {far.Namespace}"
        );
        foreach (LinkSide side in (LinkSide[])[near, far])
        {
            await side.IpAsync("link set lo up");
            await side.IpAsync($"link set {side.Interface} up");
            await side.IpAsync($"addr add {side.Address}/64 dev {side.Interface} nodad");
        }

        return link;
    }

    /// <summary>Changes what the link does, also while traffic flows.</summary>
    public async Task ShapeAsync(LinkShape shape)
    {
        await Publisher.IpAsync($"link set {Publisher.Interface} mtu {shape.Mtu}");
        await Subscriber.IpAsync($"link set {Subscriber.Interface} mtu {shape.Mtu}");
        if (shape.MarksCongestion)
        {
            // The rate is a class the queue sits under, and the whole delay is on the way back: the marks then come
            // from the queue and not from the delay.
            string dev = Publisher.Interface;
            await Publisher.TcAsync($"qdisc replace dev {dev} root handle 1: htb default 10");
            await Publisher.TcAsync(
                $"class add dev {dev} parent 1: classid 1:10 htb rate {shape.Rate}"
            );
            await Publisher.TcAsync($"qdisc add dev {dev} parent 1:10 dualpi2");
            await Subscriber.TcAsync(
                $"qdisc replace dev {Subscriber.Interface} root netem delay {shape.Delay * 2}ms"
            );
            return;
        }

        string delay = $"delay {shape.Delay}ms {shape.Jitter}ms";
        await Publisher.TcAsync(
            $"qdisc replace dev {Publisher.Interface} root netem rate {shape.Rate} {delay} loss {shape.Loss} limit {shape.Queue}"
        );
        await Subscriber.TcAsync(
            $"qdisc replace dev {Subscriber.Interface} root netem {delay} loss {shape.ReturnLoss}"
        );
    }

    /// <summary>Ends what runs on both sides, and takes the link down.</summary>
    public async ValueTask DisposeAsync()
    {
        foreach (LinkSide side in (LinkSide[])[Publisher, Subscriber])
        {
            string running = await Root.TryReadAsync($"ip netns pids {side.Namespace}");
            if (running.Length > 0)
            {
                _ = await Root.TryReadAsync($"kill {running.ReplaceLineEndings(" ")}");
            }

            _ = await Root.TryReadAsync($"ip netns del {side.Namespace}");
        }
    }
}
