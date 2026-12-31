/// <summary>Cuts one of a machine's two network connections halfway through a run; it comes back by itself.</summary>
/// <param name="Name">The machine's name.</param>
/// <param name="Machine">The machine.</param>
internal sealed record LinkCut(string Name, Machine Machine)
{
    /// <summary>Which machine loses a connection in a run; null when none that can takes that part.</summary>
    public static LinkCut? For(AddressChange change, Fleet fleet, string publisher) =>
        change is AddressChange.PublisherLosesLink or AddressChange.ViewerLosesLink
            ? fleet
                .Machines.Where(m =>
                    m.Value.CutLink is not null
                    && string.Equals(m.Key, publisher, StringComparison.Ordinal)
                        == (change == AddressChange.PublisherLosesLink)
                )
                .Select(static m => new LinkCut(m.Key, m.Value))
                .FirstOrDefault()
            : null;

    /// <summary>Cuts the connection halfway through, and waits until it had time to come back.</summary>
    /// <param name="seconds">How long the run is.</param>
    /// <returns>A task that completes after the run.</returns>
    public async Task RunAsync(int seconds)
    {
        await Task.Delay(TimeSpan.FromSeconds(seconds / 2.0), TimeProvider.System);
        await Machine.ChangeAsync(Machine.CutLink!);
        await Task.Delay(TimeSpan.FromSeconds((seconds / 2.0) + 15), TimeProvider.System);
    }
}
