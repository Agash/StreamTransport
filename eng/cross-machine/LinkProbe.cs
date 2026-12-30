using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;

/// <summary>Pings a machine beside a session, to tell a link that stops from a stream that comes late.</summary>
/// <remarks>
/// The pings share nothing with the session but the link, so one that takes long shows that nothing passed at that
/// moment, whatever was sent. A Wi-Fi station that scans for access points stops for about 100 ms, for example.
/// </remarks>
internal sealed class LinkProbe
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(50);

    // Longer than a loaded home network takes, and shorter than a stall that moves a frame or a click noticeably.
    private static readonly TimeSpan Stalled = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);

    private int _sent;
    private int _late;

    /// <summary>Whether the link stopped at any moment.</summary>
    public bool Stopped => _late > 0;

    /// <summary>The share of the session the link stood still for.</summary>
    public double Share => _sent == 0 ? 0 : (double)_late / _sent;

    /// <summary>Pings until the time is over and every answer is in.</summary>
    public async Task RunAsync(string host, TimeSpan duration)
    {
        IPAddress address = (await Dns.GetHostAddressesAsync(host))[0];
        var watch = Stopwatch.StartNew();
        using PeriodicTimer timer = new(Interval, TimeProvider.System);
        List<Task> answers = [];
        while (watch.Elapsed < duration && await timer.WaitForNextTickAsync())
        {
            answers.Add(PingAsync(address));
        }

        await Task.WhenAll(answers);
    }

    private async Task PingAsync(IPAddress address)
    {
        using Ping ping = new();
        PingReply reply = await ping.SendPingAsync(address, Timeout);
        _ = Interlocked.Increment(ref _sent);
        if (
            reply.Status != IPStatus.Success
            || reply.RoundtripTime > (long)Stalled.TotalMilliseconds
        )
        {
            _ = Interlocked.Increment(ref _late);
        }
    }
}
