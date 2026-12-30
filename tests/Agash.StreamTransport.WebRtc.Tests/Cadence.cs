namespace Agash.StreamTransport.WebRtc.Tests;

// Sends at a steady cadence, as a media source does, until something is done or time runs out.
internal static class Cadence
{
    public static async Task SendUntilAsync(
        Action send,
        Task done,
        TimeSpan period,
        TimeSpan timeout
    )
    {
        using CancellationTokenSource expiry = new(timeout, TimeProvider.System);
        using PeriodicTimer timer = new(period, TimeProvider.System);
        try
        {
            do
            {
                send();
            } while (!done.IsCompleted && await timer.WaitForNextTickAsync(expiry.Token));
        }
        catch (OperationCanceledException)
        {
            // The timeout passed; the caller asserts on done.
        }
    }
}
