using System.Collections.Immutable;

namespace Agash.StreamTransport;

/// <summary>
/// Asks one provider for its devices, for a limited time. Listing runs a driver's code in this process (DirectShow loads
/// every camera's filter to name it), and a driver that hangs never returns and cannot be interrupted.
/// </summary>
/// <typeparam name="T">What the provider lists.</typeparam>
/// <param name="list">Lists the devices.</param>
/// <param name="timeProvider">The clock for the limit.</param>
internal sealed class DeviceListing<T>(
    Func<CancellationToken, ValueTask<ImmutableArray<T>>> list,
    TimeProvider timeProvider
)
{
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(10);

    private Task? _abandoned;

    /// <summary>Lists the devices.</summary>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>The devices.</returns>
    /// <exception cref="TimeoutException">
    /// The provider did not answer in time, or still has not answered since. Such a provider is not asked again, so that
    /// each attempt does not cost another thread.
    /// </exception>
    public async Task<ImmutableArray<T>> ListAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _abandoned) is { IsCompleted: false })
        {
            throw new TimeoutException("The devices asked for earlier have still not been listed.");
        }

        Task<ImmutableArray<T>> listing = Task.Run(
            () => list(cancellationToken).AsTask(),
            CancellationToken.None
        );
        try
        {
            return await listing
                .WaitAsync(_limit, timeProvider, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            if (!listing.IsCompleted)
            {
                Volatile.Write(ref _abandoned, listing);
            }
        }
    }
}
