using System.Net;
using System.Security.Cryptography;

/// <summary>Gives a machine its addresses for a run and changes them halfway.</summary>
internal sealed class AddressMove
{
    private readonly Machine _machine;
    private readonly bool _both;
    private readonly string _first;
    private readonly string _second;

    private AddressMove(string name, Machine machine, bool both, string prefix)
    {
        Name = name;
        _machine = machine;
        _both = both;
        _first = NewAddress(prefix);
        _second = NewAddress(prefix);
    }

    /// <summary>Gets the name of the machine whose addresses change.</summary>
    public string Name { get; }

    /// <summary>Gets whether the machine is without a path for a while, which it says.</summary>
    public bool LeavesAGap => !_both;

    /// <summary>Gets the switches that keep the machine to these addresses.</summary>
    public string[] Switches => ["--address", $"{_first},{_second}"];

    /// <summary>Which machine's addresses change in a run; null when none that can be given addresses takes that part.</summary>
    public static AddressMove? For(AddressChange change, Fleet fleet, string publisher)
    {
        if (
            fleet.AddressPrefix is not { } prefix
            || change
                is AddressChange.None
                    or AddressChange.PublisherLosesLink
                    or AddressChange.ViewerLosesLink
        )
        {
            return null;
        }

        string? name = fleet
            .Machines.Where(m =>
                m.Value is { AddAddress: not null, RemoveAddress: not null }
                && string.Equals(m.Key, publisher, StringComparison.Ordinal)
                    == (change != AddressChange.ViewerMoves)
            )
            .Select(static m => m.Key)
            .FirstOrDefault();
        return name is null
            ? null
            : new AddressMove(
                name,
                fleet.Machines[name],
                change == AddressChange.PublisherLosesOne,
                prefix
            );
    }

    /// <summary>Gives the machine the addresses it starts with.</summary>
    /// <returns>A task that completes when they can be used.</returns>
    public async Task PrepareAsync()
    {
        await AddAsync(_first);
        if (_both)
        {
            await AddAsync(_second);
        }

        // Duplicate address detection takes a second or two (RFC 4862 section 5.4).
        await Task.Delay(TimeSpan.FromSeconds(4), TimeProvider.System);
    }

    /// <summary>Changes the addresses halfway through the run, and takes what is left away after it.</summary>
    /// <param name="log">What the machine says, for the address it uses.</param>
    /// <param name="seconds">How long the run is.</param>
    /// <returns>A task that completes after the run.</returns>
    public async Task RunAsync(PeerLog log, int seconds)
    {
        await Task.Delay(TimeSpan.FromSeconds(seconds / 2.0), TimeProvider.System);
        bool second = _both && IPAddress.Parse(_second).Equals(log.LocalAddress);
        await RemoveAsync(second ? _second : _first);
        if (!_both)
        {
            await AddAsync(_second);
        }

        await Task.Delay(TimeSpan.FromSeconds((seconds / 2.0) + 10), TimeProvider.System);
        await RemoveAsync(second ? _first : _second);
    }

    private static string NewAddress(string prefix)
    {
        string host = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        return $"{prefix}{host[..4]}:{host[4..8]}:{host[8..12]}:{host[12..]}";
    }

    private Task AddAsync(string address) =>
        _machine.ChangeAddressAsync(_machine.AddAddress!, address);

    private Task RemoveAsync(string address) =>
        _machine.ChangeAddressAsync(_machine.RemoveAddress!, address);
}
