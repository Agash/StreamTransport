using System.Collections.Immutable;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>Names of devices of one model, which share a card name.</summary>
internal static class V4l2NodeNames
{
    /// <summary>Renames the devices whose name another has too.</summary>
    /// <typeparam name="T">What describes a device.</typeparam>
    /// <param name="devices">The devices.</param>
    /// <param name="name">The name of one.</param>
    /// <param name="rename">Gives one a name of its own, with its path.</param>
    /// <returns>The devices in their order.</returns>
    public static ImmutableArray<T> TellApart<T>(
        ImmutableArray<T> devices,
        Func<T, string> name,
        Func<T, T> rename
    )
    {
        HashSet<string> shared =
        [
            with(StringComparer.Ordinal),
            .. devices
                .GroupBy(name, StringComparer.Ordinal)
                .Where(static group => group.Count() > 1)
                .Select(static group => group.Key),
        ];
        return
        [
            .. devices.Select(device => shared.Contains(name(device)) ? rename(device) : device),
        ];
    }
}
