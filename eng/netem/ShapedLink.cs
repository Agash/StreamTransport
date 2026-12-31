/// <summary>A pair of virtual interfaces between two hosts, whose traffic tc shapes: a cable, or a modem.</summary>
/// <param name="number">Its number, which is in its addresses and names, and ranks its default route.</param>
/// <param name="near">The host on the publisher's side.</param>
/// <param name="far">The host it leads to.</param>
internal sealed class ShapedLink(int number, Host near, Host far)
{
    private readonly string _near = $"rig-a{number}";
    private readonly string _far = $"rig-b{number}";
    private int _connections;

    /// <summary>
    /// Plugs it in: the near side has a default route over it, behind those of the links before it. It has another
    /// network each time, as a modem has that dials in again.
    /// </summary>
    public async Task ConnectAsync()
    {
        string network = $"fd5e:57:{(10 * _connections++) + number}:";
        await Root.RunAsync(
            $"ip link add {_near} netns {near.Name} type veth peer name {_far} netns {far.Name}"
        );
        await near.IpAsync($"link set {_near} up");
        await far.IpAsync($"link set {_far} up");
        await near.IpAsync($"addr add {network}:1/64 dev {_near} nodad");
        await far.IpAsync($"addr add {network}:2/64 dev {_far} nodad");
        await near.IpAsync(
            $"route add default via {network}:2 dev {_near} metric {(number + 1) * 100}"
        );
    }

    /// <summary>Pulls it out: the interface is gone, as when a USB modem is.</summary>
    public Task DisconnectAsync() => near.IpAsync($"link del {_near}");

    /// <summary>Changes what it does, also while traffic flows.</summary>
    public async Task ShapeAsync(LinkShape shape)
    {
        await near.IpAsync($"link set {_near} mtu {shape.Mtu}");
        await far.IpAsync($"link set {_far} mtu {shape.Mtu}");
        if (shape.MarksCongestion)
        {
            // The rate is a class the queue sits under, and the whole delay is on the way back: the marks then come
            // from the queue and not from the delay.
            await near.RunAsync($"tc qdisc replace dev {_near} root handle 1: htb default 10");
            await near.RunAsync(
                $"tc class add dev {_near} parent 1: classid 1:10 htb rate {shape.Rate}"
            );
            await near.RunAsync($"tc qdisc add dev {_near} parent 1:10 dualpi2");
            await far.RunAsync($"tc qdisc replace dev {_far} root netem delay {shape.Delay * 2}ms");
            return;
        }

        string delay = $"delay {shape.Delay}ms {shape.Jitter}ms";
        await near.RunAsync(
            $"tc qdisc replace dev {_near} root netem rate {shape.Rate} {delay} loss {shape.Loss} limit {shape.Queue}"
        );
        await far.RunAsync(
            $"tc qdisc replace dev {_far} root netem {delay} loss {shape.ReturnLoss}"
        );
    }
}
